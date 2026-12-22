namespace CodeControl.Insight.Domain.Devices;

public enum ChannelKind
{
    Analog,
    Digital
}

public sealed record ChannelDefinition(string Code, ChannelKind Kind, string DefaultName);

/// <summary>
/// Descreve os canais físicos de uma placa. Novas placas entram aqui, sem alterar o restante do sistema.
/// </summary>
public sealed record DeviceModel(string Code, string DisplayName, IReadOnlyList<ChannelDefinition> Channels)
{
    public static readonly DeviceModel Acquisition4Ai4Di = new(
        "CC-ACQ-4AI4DI",
        "CodeControl Acquisition 4AI/4DI",
        [
            new("AI1", ChannelKind.Analog, "Analógica 01"),
            new("AI2", ChannelKind.Analog, "Analógica 02"),
            new("AI3", ChannelKind.Analog, "Analógica 03"),
            new("AI4", ChannelKind.Analog, "Analógica 04"),
            new("DI1", ChannelKind.Digital, "Digital 01"),
            new("DI2", ChannelKind.Digital, "Digital 02"),
            new("DI3", ChannelKind.Digital, "Digital 03"),
            new("DI4", ChannelKind.Digital, "Digital 04")
        ]);

    private static readonly IReadOnlyDictionary<string, DeviceModel> Known =
        new[] { Acquisition4Ai4Di }.ToDictionary(m => m.Code, StringComparer.OrdinalIgnoreCase);

    public static bool IsSupported(string code) => Known.ContainsKey(code);

    public static DeviceModel Get(string code) =>
        Known.TryGetValue(code, out var model)
            ? model
            : throw new DomainException($"O modelo de placa \"{code}\" não é reconhecido por esta versão do Insight.");
}
