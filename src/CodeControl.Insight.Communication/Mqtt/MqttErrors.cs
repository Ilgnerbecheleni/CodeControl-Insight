using System.Net.Sockets;
using System.Security.Authentication;
using CodeControl.Insight.Application.Abstractions;
using MQTTnet;

namespace CodeControl.Insight.Communication.Mqtt;

/// <summary>Traduz falhas técnicas de conexão em mensagens que o usuário consegue resolver.</summary>
internal static class MqttErrors
{
    public static ConnectionTestResult Translate(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain }:
                    return new(false, "O endereço do broker não foi encontrado.", "Confira o host digitado e a conexão com a internet (DNS).");
                case SocketException { SocketErrorCode: SocketError.ConnectionRefused }:
                    return new(false, "O broker recusou a conexão nesta porta.", "Confira a porta. O padrão é 8883 com TLS e 1883 sem TLS.");
                case SocketException:
                    return new(false, "O broker está inacessível.", "Verifique a rede, o endereço e o firewall.");
                case AuthenticationException:
                    return new(false, "O certificado do broker não foi aceito.", "Verifique se o host corresponde ao certificado e se ele está dentro da validade.");
                case OperationCanceledException or TimeoutException:
                    return new(false, "O broker não respondeu a tempo.", "Verifique o endereço, a porta e se o uso de TLS está correto.");
            }
        }
        return exception is MQTTnet.Exceptions.MqttCommunicationException
            ? new(false, "A conexão foi interrompida pelo broker.", "Isso é comum quando a porta exige TLS e ele está desligado, ou o contrário.")
            : new(false, exception.Message);
    }

    public static ConnectionTestResult Translate(MqttClientConnectResult result) => result.ResultCode switch
    {
        MqttClientConnectResultCode.Success => new(true, "Conexão realizada com sucesso."),
        MqttClientConnectResultCode.BadUserNameOrPassword or MqttClientConnectResultCode.NotAuthorized => new(false, "Usuário ou senha recusados pelo broker."),
        MqttClientConnectResultCode.ClientIdentifierNotValid => new(false, "O broker não aceitou o Client ID.", "Deixe o campo em branco para usar um identificador automático."),
        MqttClientConnectResultCode.ServerUnavailable or MqttClientConnectResultCode.ServerBusy => new(false, "O broker está temporariamente indisponível."),
        MqttClientConnectResultCode.UnsupportedProtocolVersion => new(false, "O broker não aceita a versão 3.1.1 do MQTT."),
        _ => new(false, $"O broker recusou a conexão ({result.ResultCode}).")
    };
}
