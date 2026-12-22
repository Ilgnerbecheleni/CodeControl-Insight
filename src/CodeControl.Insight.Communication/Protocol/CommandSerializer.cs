using System.Text.Json;
using System.Text.Json.Serialization;
using CodeControl.Insight.Application.Abstractions;

namespace CodeControl.Insight.Communication.Protocol;

/// <summary>Monta os comandos enviados à placa no tópico <c>config</c>.</summary>
public static class CommandSerializer
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string Serialize(DeviceCommand command) => JsonSerializer.Serialize(new
    {
        SchemaVersion = MessageParser.SchemaVersion,
        command.RequestId,
        Action = command.Kind switch
        {
            DeviceCommandKind.Pair => "pair",
            DeviceCommandKind.Release => "release",
            DeviceCommandKind.Identify => "identify",
            _ => "configure"
        },
        command.InstallationId,
        command.Proof,
        command.PublishIntervalSeconds,
        CounterEdges = command.CounterEdges?.ToDictionary(e => e.Key, e => e.Value.ToString().ToLowerInvariant())
    }, Json);
}
