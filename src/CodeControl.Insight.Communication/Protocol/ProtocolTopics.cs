namespace CodeControl.Insight.Communication.Protocol;

/// <summary>Tópicos do protocolo CodeControl, versão 1. Veja docs/protocolo-mqtt.md.</summary>
public static class ProtocolTopics
{
    public const string DefaultBase = "codecontrol";
    public const string Telemetry = "telemetry";
    public const string Status = "status";
    public const string Events = "events";
    public const string Info = "info";
    public const string Config = "config";
    public const string ConfigAck = "config/ack";

    /// <summary>Assuntos publicados pelas placas.</summary>
    public static readonly string[] FromDevice = [Telemetry, Status, Events, Info, ConfigAck];

    public static string Build(string baseTopic, string hardwareId, string subject) => $"{baseTopic}/{hardwareId}/{subject}";

    public static bool TryParse(string baseTopic, string topic, out string hardwareId, out string subject)
    {
        (hardwareId, subject) = ("", "");
        if (!topic.StartsWith(baseTopic + "/", StringComparison.Ordinal)) return false;
        var rest = topic.AsSpan(baseTopic.Length + 1);
        var slash = rest.IndexOf('/');
        if (slash <= 0) return false;
        hardwareId = rest[..slash].ToString();
        subject = rest[(slash + 1)..].ToString();
        return true;
    }
}
