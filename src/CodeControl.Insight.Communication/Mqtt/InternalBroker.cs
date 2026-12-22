using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Communication.Protocol;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Devices;
using MQTTnet;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace CodeControl.Insight.Communication.Mqtt;

/// <summary>
/// Broker MQTT embutido, exclusivo para placas. Exige usuário e senha e cada placa só enxerga os próprios
/// tópicos, porque o Client ID precisa ser igual ao identificador dela.
/// </summary>
internal sealed class InternalBroker(InternalBrokerSettings settings, string password, string certificatePassword, Func<MqttApplicationMessage, Task> onMessage, Action onClientsChanged) : IAsyncDisposable
{
    private MqttServer? _server;
    private int _clients;

    public int Clients => Volatile.Read(ref _clients);

    public async Task StartAsync()
    {
        var address = ListenAddress(settings);
        var options = new MqttServerOptionsBuilder().WithDefaultCommunicationTimeout(TimeSpan.FromSeconds(10)).WithMaxPendingMessagesPerClient(200);
        if (settings.UseTls)
        {
            options.WithoutDefaultEndpoint().WithEncryptedEndpoint().WithEncryptedEndpointPort(settings.Port)
                .WithEncryptedEndpointBoundIPAddress(address).WithEncryptedEndpointBoundIPV6Address(IPAddress.None)
                .WithEncryptionCertificate(LoadCertificate(settings.CertificatePath, certificatePassword));
        }
        else
        {
            options.WithDefaultEndpoint().WithDefaultEndpointPort(settings.Port)
                .WithDefaultEndpointBoundIPAddress(address).WithDefaultEndpointBoundIPV6Address(IPAddress.None);
        }

        _server = new MqttServerFactory().CreateMqttServer(options.Build());
        _server.ValidatingConnectionAsync += Authorize;
        _server.InterceptingPublishAsync += PublishFromDevice;
        _server.InterceptingSubscriptionAsync += SubscribeFromDevice;
        _server.ClientConnectedAsync += _ => CountAsync(1);
        _server.ClientDisconnectedAsync += _ => CountAsync(-1);
        await _server.StartAsync();
    }

    public Task SendAsync(string topic, string payload, CancellationToken ct)
    {
        var message = new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(payload).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build();
        return _server!.InjectApplicationMessage(new InjectedMqttApplicationMessage(message) { SenderClientId = "" }, ct);
    }

    private Task CountAsync(int change)
    {
        Interlocked.Add(ref _clients, change);
        onClientsChanged();
        return Task.CompletedTask;
    }

    private Task Authorize(ValidatingConnectionEventArgs args)
    {
        if (args.RemoteEndPoint is IPEndPoint remote && !IsPrivate(remote.Address)) args.ReasonCode = MqttConnectReasonCode.NotAuthorized;
        else if (!Same(args.UserName, settings.UserName) | !Same(args.Password, password)) args.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
        else if (!Device.IsValidHardwareId(args.ClientId)) args.ReasonCode = MqttConnectReasonCode.ClientIdentifierNotValid;
        else args.ReasonCode = MqttConnectReasonCode.Success;
        return Task.CompletedTask;
    }

    private async Task PublishFromDevice(InterceptingPublishEventArgs args)
    {
        if (string.IsNullOrEmpty(args.ClientId)) return; // comando enviado pelo próprio aplicativo
        var allowed = ProtocolTopics.TryParse(ProtocolTopics.DefaultBase, args.ApplicationMessage.Topic, out var id, out var subject)
            && id == args.ClientId && ProtocolTopics.FromDevice.Contains(subject)
            && args.ApplicationMessage.Payload.Length <= MessageParser.MaxPayloadBytes;
        args.ProcessPublish = allowed;
        if (allowed) await onMessage(args.ApplicationMessage);
        else args.Response.ReasonCode = MqttPubAckReasonCode.NotAuthorized;
    }

    private static Task SubscribeFromDevice(InterceptingSubscriptionEventArgs args)
    {
        if (args.TopicFilter.Topic == ProtocolTopics.Build(ProtocolTopics.DefaultBase, args.ClientId, ProtocolTopics.Config)) return Task.CompletedTask;
        args.ProcessSubscription = false;
        args.Response.ReasonCode = MqttSubscribeReasonCode.NotAuthorized;
        return Task.CompletedTask;
    }

    public static IPAddress ListenAddress(InternalBrokerSettings settings) => settings.ListenMode == BrokerListenMode.ThisComputer
        ? IPAddress.Loopback
        : IPAddress.TryParse(settings.ListenAddress, out var address) ? address : IPAddress.Any;

    /// <summary>Aceita apenas endereços de rede local. O broker interno nunca atende clientes da internet.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily != AddressFamily.InterNetwork) return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254;
    }

    private static X509Certificate2 LoadCertificate(string path, string password)
    {
        try
        {
            var certificate = X509CertificateLoader.LoadPkcs12FromFile(path, password);
            return certificate.HasPrivateKey ? certificate : throw new DomainException("O certificado não contém a chave privada.");
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new DomainException("Não foi possível abrir o certificado. Confira o arquivo e a senha.");
        }
    }

    // Comparação em tempo constante para não revelar partes da senha pelo tempo de resposta.
    private static bool Same(string? a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a ?? ""), Encoding.UTF8.GetBytes(b));

    public async ValueTask DisposeAsync()
    {
        if (_server is null) return;
        try
        {
            if (_server.IsStarted) await _server.StopAsync();
        }
        finally
        {
            _server.Dispose();
        }
    }
}
