using System.Buffers;
using System.Globalization;
using System.Text.Json;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Communication.Protocol;

/// <summary>
/// Valida e traduz o JSON recebido. Nada do que chega pela rede é confiável: tamanho, versão, identidade
/// e tipos são conferidos antes de a mensagem entrar no sistema.
/// </summary>
public static class MessageParser
{
    public const int SchemaVersion = 1;
    public const int MaxPayloadBytes = 64 * 1024;
    private const int MaxChannels = 256;
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 8 };

    /// <summary>Devolve nulo e o motivo quando a mensagem não segue o protocolo.</summary>
    public static DeviceFrame? Parse(string hardwareId, string subject, ReadOnlySequence<byte> payload, DateTime receivedUtc, out string? error)
    {
        error = null;
        if (!Device.IsValidHardwareId(hardwareId)) return Reject(out error, "identificador inválido no tópico");
        if (payload.Length > MaxPayloadBytes) return Reject(out error, "mensagem maior que 64 KB");
        if (payload.IsEmpty) return Reject(out error, "mensagem vazia");
        try
        {
            using var document = JsonDocument.Parse(payload, Options);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Reject(out error, "o conteúdo não é um objeto JSON");
            if (Long(root, "schemaVersion") is not { } version) return Reject(out error, "schemaVersion ausente");
            if (version != SchemaVersion) return Reject(out error, $"versão {version} do protocolo não suportada");
            if (Text(root, "deviceId") != hardwareId) return Reject(out error, "deviceId diferente do tópico");

            return subject switch
            {
                ProtocolTopics.Telemetry or ProtocolTopics.Events => Telemetry(root, hardwareId, receivedUtc),
                ProtocolTopics.Status => root.TryGetProperty("online", out var online) && online.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? new StatusFrame(hardwareId, receivedUtc, online.GetBoolean(), Text(root, "reason"))
                    : Reject(out error, "campo online ausente"),
                ProtocolTopics.Info => Info(root, hardwareId, receivedUtc),
                ProtocolTopics.ConfigAck => Text(root, "requestId") is { Length: > 0 } id && Text(root, "result") is { Length: > 0 } result
                    ? new CommandAckFrame(hardwareId, receivedUtc, id, result, Text(root, "message"))
                    : Reject(out error, "confirmação sem requestId ou result"),
                _ => Reject(out error, "assunto desconhecido")
            };
        }
        catch (JsonException)
        {
            return Reject(out error, "JSON inválido");
        }
    }

    private static TelemetryFrame Telemetry(JsonElement root, string hardwareId, DateTime receivedUtc) => new(hardwareId, receivedUtc)
    {
        BootId = Text(root, "bootId"),
        Sequence = Long(root, "sequence") is { } s and >= 0 ? s : null,
        SourceUtc = Text(root, "timestamp") is { } text
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time.UtcDateTime : null,
        Analog = Channels(root, "analog", e => e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var v) && double.IsFinite(v) ? v : (double?)null),
        Digital = Channels(root, "digital", e => e.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when e.TryGetInt32(out var n) && n is 0 or 1 => n == 1,
            _ => (bool?)null
        }),
        Counters = Accumulators(root, "counters"),
        RuntimeSeconds = Accumulators(root, "runtimeSeconds"),
        Rssi = Long(root, "rssi") is { } rssi and > -200 and < 100 ? (int)rssi : null,
        UptimeSeconds = Long(root, "uptimeSeconds")
    };

    private static InfoFrame Info(JsonElement root, string hardwareId, DateTime receivedUtc)
    {
        var pairing = root.TryGetProperty("pairing", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
        return new InfoFrame(hardwareId, receivedUtc)
        {
            Model = Text(root, "model") ?? "",
            Firmware = Text(root, "firmware"),
            HardwareRevision = Text(root, "hardwareRevision"),
            Capabilities = root.TryGetProperty("capabilities", out var list) && list.ValueKind == JsonValueKind.Array
                ? [.. list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Take(32)]
                : [],
            Owner = pairing.ValueKind == JsonValueKind.Object ? Text(pairing, "owner") : null,
            RequiresCode = pairing.ValueKind == JsonValueKind.Object && pairing.TryGetProperty("requiresCode", out var code) && code.ValueKind == JsonValueKind.True,
            IsSimulated = root.TryGetProperty("simulated", out var simulated) && simulated.ValueKind == JsonValueKind.True
        };
    }

    private static Dictionary<string, T> Channels<T>(JsonElement root, string name, Func<JsonElement, T> read)
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        if (!root.TryGetProperty(name, out var group) || group.ValueKind != JsonValueKind.Object) return result;
        foreach (var item in group.EnumerateObject().Take(MaxChannels)) result[item.Name] = read(item.Value);
        return result;
    }

    private static Dictionary<string, long> Accumulators(JsonElement root, string name) =>
        Channels(root, name, e => e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var v) && v >= 0 ? v : -1)
            .Where(x => x.Value >= 0).ToDictionary(StringComparer.Ordinal);

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: <= 256 } text ? text : null;

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static DeviceFrame? Reject(out string? error, string reason)
    {
        error = reason;
        return null;
    }
}
