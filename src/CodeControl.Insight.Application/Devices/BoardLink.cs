using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Application.Devices;

/// <summary>
/// Conversa de comando e confirmação com a placa. Fica separado do cadastro para que um configurador
/// independente possa reutilizá-lo no futuro.
/// </summary>
public sealed class BoardLink(DiscoveryRegistry discovery, IDeviceCommandSender sender, ISettingsStore settings)
{
    private static readonly TimeSpan AckTimeout = TimeSpan.FromSeconds(8);

    /// <summary>Quando a placa pede confirmação no botão físico, a pessoa precisa de tempo para chegar até ela.</summary>
    private static readonly TimeSpan PairTimeout = TimeSpan.FromSeconds(60);

    public IReadOnlyList<InfoFrame> OnlineBoards => discovery.Online;

    private string InstallationId => settings.Get<InstallationSettings>().InstallationId;

    public async Task<InfoFrame> PairAsync(string hardwareId, string? code, CancellationToken ct)
    {
        var info = discovery.Find(hardwareId) ?? throw new DomainException("A placa não está mais disponível. Verifique se ela está ligada e conectada.");
        if (!DeviceModel.IsSupported(info.Model)) throw new DomainException("Este modelo de placa não é compatível com esta versão do Insight.");
        if (info.Owner is { Length: > 0 } owner && owner != InstallationId)
            throw new DomainException("Esta placa pertence a outra instalação do Insight. Desassocie-a no computador de origem ou restaure a placa.");
        if (info.RequiresCode && string.IsNullOrWhiteSpace(code))
            throw new ValidationException([new("Code", "Informe o código de autorização exibido na página da placa.")]);

        // Placas sem suporte ao comando já foram autorizadas pelas credenciais do broker.
        if (!info.Can(DeviceCapability.Pair)) return info;

        var requestId = NewId();
        var proof = string.IsNullOrWhiteSpace(code) ? null : PairingToken.Prove(code, requestId, hardwareId, InstallationId);
        var ack = await SendAsync(hardwareId, new DeviceCommand(DeviceCommandKind.Pair, requestId) { InstallationId = InstallationId, Proof = proof }, PairTimeout, ct);
        return ack?.Result switch
        {
            "accepted" => info,
            null => throw new DomainException("A placa não confirmou a associação. Verifique a conexão e tente novamente."),
            "codeRequired" or "codeInvalid" => throw new ValidationException([new("Code", "O código de autorização não foi aceito pela placa.")]),
            "ownedByOther" => throw new DomainException("Esta placa pertence a outra instalação do Insight."),
            _ => throw new DomainException(ack.Message ?? "A placa recusou a associação.")
        };
    }

    public async Task ReleaseAsync(string hardwareId, CancellationToken ct)
    {
        if (discovery.Find(hardwareId)?.Can(DeviceCapability.Pair) != true) return;
        await SendAsync(hardwareId, new DeviceCommand(DeviceCommandKind.Release, NewId()) { InstallationId = InstallationId }, AckTimeout, ct);
    }

    /// <summary>Pede que a placa pisque o LED, para reconhecê-la sem depender da etiqueta.</summary>
    public async Task<bool> IdentifyAsync(string hardwareId, CancellationToken ct)
    {
        if (discovery.Find(hardwareId)?.Can(DeviceCapability.Identify) != true) return false;
        return await SendAsync(hardwareId, new DeviceCommand(DeviceCommandKind.Identify, NewId()), AckTimeout, ct) is { Result: "accepted" };
    }

    public async Task<BoardConfigurationResult> ConfigureAsync(string hardwareId, int? publishInterval, IReadOnlyDictionary<string, CountEdge> edges, CancellationToken ct)
    {
        if (discovery.Find(hardwareId) is not { } info) return BoardConfigurationResult.NotConfirmed;
        if (!info.Can(DeviceCapability.Config)) return BoardConfigurationResult.NotSupported;
        var command = new DeviceCommand(DeviceCommandKind.Config, NewId()) { PublishIntervalSeconds = publishInterval, CounterEdges = edges };
        return await SendAsync(hardwareId, command, AckTimeout, ct) is { Result: "accepted" }
            ? BoardConfigurationResult.Applied
            : BoardConfigurationResult.NotConfirmed;
    }

    private Task<CommandAckFrame?> SendAsync(string hardwareId, DeviceCommand command, TimeSpan timeout, CancellationToken ct) =>
        discovery.WaitAckAsync(command.RequestId, () => sender.SendAsync(hardwareId, command, ct), timeout, ct);

    private static string NewId() => Guid.NewGuid().ToString("N");
}
