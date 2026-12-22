using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Communication.Protocol;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;

namespace CodeControl.Insight.Communication.Mqtt;

/// <summary>Conexão com um broker externo, com reconexão automática e espera crescente entre tentativas.</summary>
internal sealed class ExternalLink(ExternalConnection connection, string password, string installationId, Func<MqttApplicationMessage, Task> onMessage, Action onChanged, ILogger logger) : IAsyncDisposable
{
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);
    private readonly CancellationTokenSource _stop = new();
    private readonly IMqttClient _client = new MqttClientFactory().CreateMqttClient();
    private volatile TaskCompletionSource _dropped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _loop = Task.CompletedTask;

    public ExternalConnection Connection { get; } = connection;
    public LinkStatus Status { get; private set; } = new(connection.Id, connection.Name, LinkState.Connecting, "Conectando…");

    public void Start()
    {
        _client.ApplicationMessageReceivedAsync += args => onMessage(args.ApplicationMessage);
        _client.DisconnectedAsync += _ =>
        {
            _dropped.TrySetResult();
            return Task.CompletedTask;
        };
        _loop = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!_stop.IsCancellationRequested)
        {
            ConnectionTestResult result;
            _dropped = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                Update(LinkState.Connecting, "Conectando…");
                result = MqttErrors.Translate(await _client.ConnectAsync(BuildOptions(Connection, password, DefaultClientId()), _stop.Token));
                if (result.Success)
                {
                    await SubscribeAsync();
                    Update(LinkState.Connected, $"Conectado a {Connection.Host}:{Connection.Port}");
                    delay = TimeSpan.FromSeconds(2);
                    await _dropped.Task.WaitAsync(_stop.Token);
                    result = new(false, "A conexão caiu. Reconectando…");
                }
                else if (_client.IsConnected)
                {
                    await _client.DisconnectAsync(new MqttClientDisconnectOptions(), _stop.Token);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                result = MqttErrors.Translate(ex);
                logger.LogWarning(ex, "Falha na conexão MQTT {Name}", Connection.Name);
            }

            Update(LinkState.Failed, result.Message);
            try
            {
                await Task.Delay(delay, _stop.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            delay = TimeSpan.FromSeconds(Math.Min(MaxDelay.TotalSeconds, delay.TotalSeconds * 2));
        }
    }

    private async Task SubscribeAsync()
    {
        var options = new MqttClientSubscribeOptionsBuilder();
        foreach (var subject in ProtocolTopics.FromDevice)
            options.WithTopicFilter($"{Connection.BaseTopic}/+/{subject}", (MqttQualityOfServiceLevel)Connection.Qos);
        await _client.SubscribeAsync(options.Build(), _stop.Token);
    }

    public Task SendAsync(string topic, string payload, CancellationToken ct) =>
        _client.PublishStringAsync(topic, payload, MqttQualityOfServiceLevel.AtLeastOnce, false, ct);

    private string DefaultClientId() => $"insight-{installationId[^Math.Min(12, installationId.Length)..]}-{Connection.Id.ToString("N")[^4..]}";

    private void Update(LinkState state, string detail)
    {
        Status = Status with { State = state, Detail = detail };
        onChanged();
    }

    public static MqttClientOptions BuildOptions(ExternalConnection connection, string password, string defaultClientId)
    {
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(connection.Host, connection.Port)
            .WithProtocolVersion(MqttProtocolVersion.V311)
            .WithClientId(connection.ClientId.Length > 0 ? connection.ClientId : defaultClientId)
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(connection.KeepAliveSeconds))
            .WithTimeout(TimeSpan.FromSeconds(10))
            // Sessão persistente: com QoS 1 ou 2, o broker guarda mensagens durante quedas curtas.
            .WithCleanSession(connection.Qos == 0);
        if (connection.UserName.Length > 0) builder.WithCredentials(connection.UserName, password);
        // Sem exceções de validação: certificado inválido significa conexão recusada.
        if (connection.UseTls) builder.WithTlsOptions(o => o.UseTls().WithTargetHost(connection.Host));
        return builder.Build();
    }

    /// <summary>Testa com um Client ID próprio, para não derrubar a conexão que já estiver em uso.</summary>
    public static async Task<ConnectionTestResult> TestAsync(ExternalConnection connection, string password, CancellationToken ct)
    {
        using var client = new MqttClientFactory().CreateMqttClient();
        try
        {
            var options = BuildOptions(connection with { ClientId = "", Qos = 0 }, password, $"insight-teste-{Guid.NewGuid().ToString("N")[..8]}");
            var result = MqttErrors.Translate(await client.ConnectAsync(options, ct));
            if (!result.Success) return result;
            var filter = $"{connection.BaseTopic}/+/{ProtocolTopics.Info}";
            var subscription = await client.SubscribeAsync(filter, MqttQualityOfServiceLevel.AtLeastOnce, ct);
            await client.TryDisconnectAsync(MqttClientDisconnectOptionsReason.NormalDisconnection, null!);
            return subscription.Items.All(i => (int)i.ResultCode < 128)
                ? result
                : new(false, "Conectou, mas o usuário não tem permissão para ler os dados das placas.", $"Libere a leitura de {connection.BaseTopic}/# no broker.");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return MqttErrors.Translate(ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _loop;
        if (_client.IsConnected) await _client.TryDisconnectAsync(MqttClientDisconnectOptionsReason.NormalDisconnection, null!);
        _client.Dispose();
        _stop.Dispose();
    }
}
