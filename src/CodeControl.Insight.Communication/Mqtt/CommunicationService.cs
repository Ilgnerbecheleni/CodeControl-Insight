using System.Collections.Concurrent;
using System.Net.Sockets;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Devices;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Communication.Protocol;
using CodeControl.Insight.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MQTTnet;

namespace CodeControl.Insight.Communication.Mqtt;

/// <summary>
/// Mantém o broker interno e as conexões externas conforme as configurações. Tudo que chega passa pela
/// mesma validação antes de ser entregue ao núcleo de aquisição.
/// </summary>
public sealed class CommunicationService(
    IFrameSink sink, DiscoveryRegistry discovery, ISettingsStore settings, ISecretProtector secrets,
    TimeProvider clock, ILogger<CommunicationService> logger) : BackgroundService, ICommunicationService, IDeviceCommandSender
{
    private static readonly TimeSpan BrokerRetry = TimeSpan.FromSeconds(15);
    private readonly SemaphoreSlim _signal = new(0);
    private readonly ConcurrentDictionary<string, Guid> _routes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> _loggedRejections = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, ExternalLink> _external = new();
    private volatile InternalBroker? _broker;
    private volatile LinkStatus _brokerStatus = new(Guid.Empty, "Broker interno", LinkState.Disabled, "Desativado");
    private InternalBrokerSettings? _appliedBroker;

    public event Action? Changed;

    public IReadOnlyList<LinkStatus> Links =>
        [_brokerStatus with { Clients = _broker?.Clients ?? 0 }, .. _external.Values.Select(l => l.Status).OrderBy(s => s.Name)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        settings.Changed += OnSettingsChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await ApplyBrokerAsync();
                await ApplyExternalAsync();
                // Se a porta estava ocupada, tenta de novo sozinho: o outro programa pode ter sido fechado.
                await _signal.WaitAsync(_brokerStatus.State == LinkState.Failed ? BrokerRetry : Timeout.InfiniteTimeSpan, stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            settings.Changed -= OnSettingsChanged;
            foreach (var link in _external.Values) await link.DisposeAsync();
            if (_broker is { } broker) await broker.DisposeAsync();
        }
    }

    private void OnSettingsChanged(Type type)
    {
        if (type == typeof(InternalBrokerSettings) || type == typeof(ExternalConnectionsSettings)) _signal.Release();
    }

    private async Task ApplyBrokerAsync()
    {
        var wanted = settings.Get<InternalBrokerSettings>();
        if (wanted == _appliedBroker && _brokerStatus.State != LinkState.Failed) return;
        if (_broker is { } old)
        {
            _broker = null;
            await old.DisposeAsync();
        }
        _appliedBroker = wanted;
        if (!wanted.Enabled)
        {
            SetBroker(LinkState.Disabled, "Desativado");
            return;
        }

        var broker = new InternalBroker(wanted, secrets.Unprotect(wanted.PasswordProtected) ?? "", secrets.Unprotect(wanted.CertificatePasswordProtected) ?? "",
            message => HandleAsync(Guid.Empty, ProtocolTopics.DefaultBase, message), () => Changed?.Invoke());
        try
        {
            if (secrets.Unprotect(wanted.PasswordProtected) is null)
                throw new DomainException("A senha das placas não pôde ser lida neste computador. Informe-a novamente em Configurações.");
            await broker.StartAsync();
            _broker = broker;
            SetBroker(LinkState.Connected, $"Ativo na porta {wanted.Port}");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha ao iniciar o broker interno");
            await broker.DisposeAsync();
            SetBroker(LinkState.Failed, DescribeBrokerFailure(ex, wanted));
        }
    }

    private async Task ApplyExternalAsync()
    {
        var wanted = settings.Get<ExternalConnectionsSettings>().Connections.Where(c => c.Enabled).ToDictionary(c => c.Id);
        foreach (var link in _external.Values)
        {
            if (wanted.TryGetValue(link.Connection.Id, out var same) && same == link.Connection) continue;
            _external.TryRemove(link.Connection.Id, out _);
            await link.DisposeAsync();
        }
        foreach (var connection in wanted.Values.Where(c => !_external.ContainsKey(c.Id)))
        {
            var link = new ExternalLink(connection, secrets.Unprotect(connection.PasswordProtected) ?? "", settings.Get<InstallationSettings>().InstallationId,
                message => HandleAsync(connection.Id, connection.BaseTopic, message), () => Changed?.Invoke(), logger);
            _external[connection.Id] = link;
            link.Start();
        }
        Changed?.Invoke();
    }

    private async Task HandleAsync(Guid linkId, string baseTopic, MqttApplicationMessage message)
    {
        if (!ProtocolTopics.TryParse(baseTopic, message.Topic, out var hardwareId, out var subject)) return;
        var frame = MessageParser.Parse(hardwareId, subject, message.Payload, clock.GetUtcNow().UtcDateTime, out var error);
        if (frame is null)
        {
            LogRejection(hardwareId, subject, error!);
            return;
        }
        _routes[hardwareId] = linkId;
        discovery.Observe(frame);
        if (frame is TelemetryFrame or StatusFrame) await sink.PostAsync(frame);
    }

    /// <summary>Registra no máximo uma rejeição por minuto por placa e assunto, para o log não crescer sem controle.</summary>
    private void LogRejection(string hardwareId, string subject, string reason)
    {
        if (!Domain.Devices.Device.IsValidHardwareId(hardwareId) || _loggedRejections.Count > 1000) return;
        var now = clock.GetUtcNow().UtcDateTime;
        var key = $"{hardwareId}/{subject}";
        if (_loggedRejections.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(1)) return;
        _loggedRejections[key] = now;
        logger.LogWarning("Mensagem de {Device} em {Subject} rejeitada: {Reason}", hardwareId, subject, reason);
    }

    public async Task<bool> SendAsync(string hardwareId, DeviceCommand command, CancellationToken cancellationToken)
    {
        if (!_routes.TryGetValue(hardwareId, out var linkId)) return false;
        var payload = CommandSerializer.Serialize(command);
        try
        {
            if (linkId == Guid.Empty)
            {
                if (_broker is not { } broker) return false;
                await broker.SendAsync(ProtocolTopics.Build(ProtocolTopics.DefaultBase, hardwareId, ProtocolTopics.Config), payload, cancellationToken);
                return true;
            }
            if (!_external.TryGetValue(linkId, out var link) || link.Status.State != LinkState.Connected) return false;
            await link.SendAsync(ProtocolTopics.Build(link.Connection.BaseTopic, hardwareId, ProtocolTopics.Config), payload, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Falha ao enviar comando para {Device}", hardwareId);
            return false;
        }
    }

    public Task<ConnectionTestResult> TestAsync(ExternalConnection connection, string password, CancellationToken cancellationToken) =>
        Task.Run(() => ExternalLink.TestAsync(connection, password, cancellationToken), cancellationToken);

    public Task<ConnectionTestResult> TestInternalAsync(InternalBrokerSettings value, CancellationToken cancellationToken) => Task.Run(() =>
    {
        if (_broker is not null && _appliedBroker is { } running && running.Port == value.Port)
            return new ConnectionTestResult(true, "O broker interno está ativo nesta porta.");
        try
        {
            using var probe = new TcpListener(InternalBroker.ListenAddress(value), value.Port);
            probe.Start();
            return new ConnectionTestResult(true, "A porta está livre e pode ser usada.");
        }
        catch (SocketException ex)
        {
            return new ConnectionTestResult(false, DescribeBrokerFailure(ex, value));
        }
    }, cancellationToken);

    private void SetBroker(LinkState state, string detail)
    {
        _brokerStatus = _brokerStatus with { State = state, Detail = detail };
        Changed?.Invoke();
    }

    private static string DescribeBrokerFailure(Exception ex, InternalBrokerSettings settings) => ex switch
    {
        DomainException => ex.Message,
        SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } => $"A porta {settings.Port} já está em uso por outro programa.",
        SocketException { SocketErrorCode: SocketError.AddressNotAvailable } => "O endereço de rede escolhido não existe mais neste computador.",
        SocketException { SocketErrorCode: SocketError.AccessDenied } => $"O Windows não permitiu usar a porta {settings.Port}.",
        _ => $"Não foi possível iniciar o broker: {ex.Message}"
    };
}
