using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Tests;

public class DeviceTests
{
    [Fact]
    public void Cadastro_cria_os_oito_canais_da_placa()
    {
        var device = Device.Create(" Caldeira ", " Sala 1 ", DateTime.UtcNow);
        Assert.Equal("Caldeira", device.Name);
        Assert.Equal(["AI1", "AI2", "AI3", "AI4", "DI1", "DI2", "DI3", "DI4"], device.Variables.Select(v => v.Channel));
        Assert.Equal(["Analógica 01", "Digital 04"], [device.Variables[0].Name, device.Variables[7].Name]);
        Assert.False(device.IsPaired);
    }

    [Fact]
    public void Cadastro_exige_nome_e_local()
    {
        var error = Assert.Throws<ValidationException>(() => Device.Create("", " ", DateTime.UtcNow));
        Assert.Equal(["Name", "Location"], error.Errors.Select(e => e.Field));
    }

    [Theory]
    [InlineData("CC-AQ-0001", true)]
    [InlineData("a/b", false)]
    [InlineData("#", false)]
    [InlineData("+++", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Identificador_da_placa_nao_aceita_caracteres_de_topico(string? id, bool valid) => Assert.Equal(valid, Device.IsValidHardwareId(id));

    [Fact]
    public void Placa_associada_nao_e_trocada_sem_desassociar()
    {
        var device = Device.Create("A", "B", DateTime.UtcNow);
        device.Pair("CC-AQ-0001", null, DateTime.UtcNow);
        Assert.Throws<DomainException>(() => device.Pair("CC-AQ-0002", null, DateTime.UtcNow));
    }
}

public class AnalogTests
{
    private static readonly AnalogSettings Level = new() { ScaleMin = 0, ScaleMax = 5000, Unit = "L" };

    [Theory]
    [InlineData(4, 0)]
    [InlineData(12, 2500)]
    [InlineData(20, 5000)]
    [InlineData(20.2, 5062.5)]
    public void Converte_corrente_para_engenharia(double milliamps, double expected) => Assert.Equal(expected, Level.Convert(milliamps), 6);

    [Theory]
    [InlineData(0, DataQuality.UnderRange)]
    [InlineData(3.59, DataQuality.UnderRange)]
    [InlineData(3.6, DataQuality.Good)]
    [InlineData(20.4, DataQuality.Good)]
    [InlineData(20.41, DataQuality.OverRange)]
    [InlineData(double.NaN, DataQuality.Invalid)]
    public void Classifica_o_sinal(double milliamps, DataQuality expected) => Assert.Equal(expected, Level.Classify(milliamps));

    [Fact]
    public void Aceita_escala_invertida_e_recusa_escala_nula()
    {
        Assert.Equal(75, new AnalogSettings { ScaleMin = 100, ScaleMax = 0 }.Convert(8), 6);
        Assert.Contains(new AnalogSettings { ScaleMin = 1, ScaleMax = 1 }.Validate(), e => e.Field == "ScaleMax");
    }
}

public class PulseCounterTests
{
    [Theory]
    [InlineData(null, 500L, true, 0L)]            // primeira leitura é referência
    [InlineData(100L, 150L, true, 50L)]
    [InlineData(100L, 100L, true, 0L)]
    [InlineData(100L, 900L, false, 800L)]         // reiniciou, mas preservou a contagem
    [InlineData(1000L, 7L, false, 7L)]            // reiniciou e perdeu a contagem
    [InlineData(1000L, 7L, true, 7L)]             // firmware zerou sem reiniciar
    [InlineData(4294967290L, 4L, true, 10L)]      // estouro de 32 bits
    [InlineData(4294967290L, 4L, false, 4L)]      // reinício perto do limite não é estouro
    public void Calcula_incremento(long? last, long current, bool sameBoot, long expected) => Assert.Equal(expected, PulseCounter.Delta(last, current, sameBoot));
}

public class ShiftTests
{
    [Theory]
    [InlineData("2027-01-10 06:00", "1º turno", "2027-01-10 06:00")]
    [InlineData("2027-01-10 23:30", "3º turno", "2027-01-10 22:00")]
    [InlineData("2027-01-10 02:00", "3º turno", "2027-01-09 22:00")]
    public void Encontra_o_turno_inclusive_de_madrugada(string at, string name, string start)
    {
        var (shift, begin) = ShiftSchedule.Default.Find(DateTime.Parse(at));
        Assert.Equal((name, DateTime.Parse(start)), (shift.Name, begin));
    }
}

public class AlarmEvaluatorTests
{
    private static readonly DateTime T0 = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Id = Guid.NewGuid();
    private static readonly DeviceSnapshot Online = new(Id, DeviceConnectionState.Online);

    private static VariableSnapshot Value(double value, DataQuality quality = DataQuality.Good) =>
        new(1, Id, VariableType.Analog) { Value = value, Quality = quality, ReceivedUtc = T0 };

    [Fact]
    public void Aplica_histerese_ao_normalizar()
    {
        var alarm = new AlarmEvaluator(new AlarmRule { Type = AlarmType.AboveLimit, Threshold = 80, Hysteresis = 5 });
        Assert.Equal(AlarmTransition.None, alarm.Evaluate(Value(80), Online, T0));
        Assert.Equal(AlarmTransition.Activated, alarm.Evaluate(Value(81), Online, T0));
        Assert.Equal(AlarmTransition.None, alarm.Evaluate(Value(76), Online, T0));
        Assert.Equal(AlarmTransition.Normalized, alarm.Evaluate(Value(75), Online, T0));
    }

    [Fact]
    public void Atraso_de_ativacao_ignora_picos_curtos()
    {
        var alarm = new AlarmEvaluator(new AlarmRule { Type = AlarmType.AboveLimit, Threshold = 80, ActivationDelaySeconds = 10 });
        Assert.Equal(AlarmTransition.None, alarm.Evaluate(Value(90), Online, T0));
        Assert.Equal(AlarmTransition.None, alarm.Evaluate(Value(70), Online, T0.AddSeconds(5)));
        Assert.Equal(AlarmTransition.None, alarm.Evaluate(Value(90), Online, T0.AddSeconds(9)));
        Assert.Equal(AlarmTransition.None, alarm.Evaluate(Value(90), Online, T0.AddSeconds(18)));
        Assert.Equal(AlarmTransition.Activated, alarm.Evaluate(Value(90), Online, T0.AddSeconds(19)));
    }

    [Fact]
    public void Dado_sem_qualidade_nao_ativa_nem_normaliza()
    {
        var alarm = new AlarmEvaluator(new AlarmRule { Type = AlarmType.BelowLimit, Threshold = 10 });
        Assert.Equal(AlarmTransition.None, alarm.Evaluate(Value(-25, DataQuality.UnderRange), Online, T0));
        Assert.Equal(AlarmTransition.Activated, alarm.Evaluate(Value(5), Online, T0));
        Assert.Equal(AlarmTransition.None, alarm.Evaluate(Value(50, DataQuality.Offline), Online, T0));
        Assert.True(alarm.IsActive);
    }

    [Fact]
    public void Detecta_dispositivo_offline_e_ausencia_de_atualizacao()
    {
        var offline = new AlarmEvaluator(new AlarmRule { Type = AlarmType.DeviceOffline });
        Assert.Equal(AlarmTransition.None, offline.Evaluate(null, new(Id, DeviceConnectionState.WaitingData), T0));
        Assert.Equal(AlarmTransition.Activated, offline.Evaluate(null, new(Id, DeviceConnectionState.Offline), T0));
        Assert.Equal(AlarmTransition.Normalized, offline.Evaluate(null, Online, T0));

        var stale = new AlarmEvaluator(new AlarmRule { Type = AlarmType.NoUpdate, Threshold = 30 });
        Assert.Equal(AlarmTransition.None, stale.Evaluate(Value(1), Online, T0.AddSeconds(30)));
        Assert.Equal(AlarmTransition.Activated, stale.Evaluate(Value(1), Online, T0.AddSeconds(31)));
    }
}
