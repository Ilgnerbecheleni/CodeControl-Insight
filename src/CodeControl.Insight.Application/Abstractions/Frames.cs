namespace CodeControl.Insight.Application.Abstractions;

/// <summary>Mensagens já validadas e traduzidas do protocolo MQTT. O núcleo não conhece JSON nem tópicos.</summary>
public abstract record DeviceFrame(string HardwareId, DateTime ReceivedUtc);

public sealed record TelemetryFrame(string HardwareId, DateTime ReceivedUtc) : DeviceFrame(HardwareId, ReceivedUtc)
{
    public string? BootId { get; init; }
    public long? Sequence { get; init; }
    public DateTime? SourceUtc { get; init; }

    /// <summary>Corrente em mA. Valor nulo significa que a placa enviou o canal, mas o conteúdo é inválido.</summary>
    public IReadOnlyDictionary<string, double?> Analog { get; init; } = new Dictionary<string, double?>();
    public IReadOnlyDictionary<string, bool?> Digital { get; init; } = new Dictionary<string, bool?>();
    public IReadOnlyDictionary<string, long> Counters { get; init; } = new Dictionary<string, long>();
    public IReadOnlyDictionary<string, long> RuntimeSeconds { get; init; } = new Dictionary<string, long>();
    public int? Rssi { get; init; }
    public long? UptimeSeconds { get; init; }
}

public sealed record StatusFrame(string HardwareId, DateTime ReceivedUtc, bool Online, string? Reason) : DeviceFrame(HardwareId, ReceivedUtc);

public sealed record InfoFrame(string HardwareId, DateTime ReceivedUtc) : DeviceFrame(HardwareId, ReceivedUtc)
{
    public string Model { get; init; } = "";
    public string? Firmware { get; init; }
    public string? HardwareRevision { get; init; }
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>Instalação do Insight à qual a placa está associada, segundo a própria placa.</summary>
    public string? Owner { get; init; }
    public bool RequiresCode { get; init; }
    public bool IsSimulated { get; init; }

    public bool Can(string capability) => Capabilities.Contains(capability, StringComparer.OrdinalIgnoreCase);
}

public sealed record CommandAckFrame(string HardwareId, DateTime ReceivedUtc, string RequestId, string Result, string? Message)
    : DeviceFrame(HardwareId, ReceivedUtc);

public static class DeviceCapability
{
    public const string Pair = "pair";
    public const string Identify = "identify";
    public const string Config = "config";
}
