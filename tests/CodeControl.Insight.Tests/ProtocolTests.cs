using System.Buffers;
using System.Text;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Devices;
using CodeControl.Insight.Communication.Protocol;

namespace CodeControl.Insight.Tests;

public class ProtocolTests
{
    private static readonly DateTime Now = new(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static DeviceFrame? Parse(string json, out string? error, string subject = "telemetry", string id = "CC-AQ-0001") =>
        MessageParser.Parse(id, subject, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json)), Now, out error);

    [Fact]
    public void Le_o_exemplo_de_telemetria_da_documentacao()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "exemplos", "telemetry.json"));
        var frame = Assert.IsType<TelemetryFrame>(Parse(json, out var error));
        Assert.Null(error);
        Assert.Equal(12.5, frame.Analog["AI1"]);
        Assert.True(frame.Digital["DI1"]);
        Assert.Equal(1542, frame.Counters["DI1"]);
        Assert.Equal(1800, frame.RuntimeSeconds["DI2"]);
        Assert.Equal((-62, 86400L, 1542L, "boot-001"), (frame.Rssi, frame.UptimeSeconds, frame.Sequence, frame.BootId));
        Assert.Equal(new DateTime(2027, 1, 1, 10, 30, 0, DateTimeKind.Utc), frame.SourceUtc);
    }

    [Theory]
    [InlineData("status.json", "status", typeof(StatusFrame))]
    [InlineData("status-last-will.json", "status", typeof(StatusFrame))]
    [InlineData("event.json", "events", typeof(TelemetryFrame))]
    [InlineData("info.json", "info", typeof(InfoFrame))]
    [InlineData("config-ack.json", "config/ack", typeof(CommandAckFrame))]
    public void Exemplos_publicados_pela_placa_sao_validos(string file, string subject, Type type)
    {
        var frame = Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "exemplos", file)), out var error, subject);
        Assert.Null(error);
        Assert.IsType(type, frame);
    }

    [Theory]
    [InlineData("nada", "JSON inválido")]
    [InlineData("[]", "não é um objeto")]
    [InlineData("{}", "schemaVersion ausente")]
    [InlineData("{\"schemaVersion\":2,\"deviceId\":\"CC-AQ-0001\"}", "não suportada")]
    [InlineData("{\"schemaVersion\":1,\"deviceId\":\"OUTRA\"}", "diferente do tópico")]
    public void Recusa_mensagens_fora_do_contrato(string json, string reason)
    {
        Assert.Null(Parse(json, out var error));
        Assert.Contains(reason, error);
    }

    [Fact]
    public void Canal_com_tipo_errado_vira_invalido_sem_descartar_os_demais()
    {
        var frame = (TelemetryFrame)Parse("""{"schemaVersion":1,"deviceId":"CC-AQ-0001","analog":{"AI1":"x","AI2":5},"digital":{"DI1":7,"DI2":1},"counters":{"DI1":-4,"DI2":9}}""", out _)!;
        Assert.Null(frame.Analog["AI1"]);
        Assert.Equal(5, frame.Analog["AI2"]);
        Assert.Null(frame.Digital["DI1"]);
        Assert.True(frame.Digital["DI2"]);
        Assert.False(frame.Counters.ContainsKey("DI1"));
    }

    [Fact]
    public void Recusa_mensagem_grande_demais()
    {
        Assert.Null(Parse(new string(' ', MessageParser.MaxPayloadBytes + 1), out var error));
        Assert.Contains("64 KB", error);
    }

    [Theory]
    [InlineData("codecontrol/A1/config/ack", true, "A1", "config/ack")]
    [InlineData("codecontrol/A1", false, "", "")]
    [InlineData("outro/A1/telemetry", false, "", "")]
    public void Interpreta_topicos(string topic, bool ok, string id, string subject)
    {
        Assert.Equal(ok, ProtocolTopics.TryParse("codecontrol", topic, out var foundId, out var foundSubject));
        if (ok) Assert.Equal((id, subject), (foundId, foundSubject));
    }

    [Theory]
    [InlineData("ccaq:1:CC-AQ-0001", true, null)]
    [InlineData("ccaq:1:CC-AQ-0001:123456", true, "123456")]
    [InlineData("ccaq:2:CC-AQ-0001", false, null)]
    [InlineData("https://exemplo.com", false, null)]
    public void Formato_do_qr_code_futuro(string text, bool ok, string? code)
    {
        Assert.Equal(ok, PairingToken.TryParse(text, out var token));
        if (ok) Assert.Equal(new PairingToken("CC-AQ-0001", code), token);
    }
}
