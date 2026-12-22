using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Alarms;
using CodeControl.Insight.Application.History;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Tests;

public class AcquisitionTests
{
    private const string Board = "CC-AQ-0001";

    private static TelemetryFrame Frame(long sequence, DateTime? at = null, string boot = "b1", double ai1 = 12, bool di1 = false, long count = 0, long? runtime = null, bool clock = true)
    {
        var time = at ?? DateTime.UtcNow;
        return new TelemetryFrame(Board, DateTime.UtcNow)
        {
            BootId = boot,
            Sequence = sequence,
            SourceUtc = clock ? time : null,
            Analog = new Dictionary<string, double?> { ["AI1"] = ai1 },
            Digital = new Dictionary<string, bool?> { ["DI1"] = di1 },
            Counters = new Dictionary<string, long> { ["DI1"] = count },
            RuntimeSeconds = runtime is { } r ? new Dictionary<string, long> { ["DI1"] = r } : new Dictionary<string, long>()
        };
    }

    private static Variable V(Device device, string channel) => device.Variables.Single(v => v.Channel == channel);

    private static void Mode(Device device, DigitalSettings settings) => V(device, "DI1").Configure("Entrada", true, settings);

    [Fact]
    public async Task Leitura_convertida_fica_atual_e_deixa_de_ser_ao_perder_comunicacao()
    {
        await using var app = await TestHost.StartAsync();
        var device = await app.AddPairedAsync(Board, d => V(d, "AI1").Configure("Nível", true, new AnalogSettings { ScaleMin = 0, ScaleMax = 5000 }));
        var id = V(device, "AI1").Id;
        await app.Engine.PostAsync(Frame(1));
        await TestHost.Until(() => app.Live.Variable(id)?.Value is not null);
        var snapshot = app.Live.Variable(id)!;
        Assert.Equal((12.0, 2500.0, DataQuality.Good, true), (snapshot.Raw!.Value, snapshot.Value!.Value, snapshot.Quality, snapshot.IsCurrent));
        Assert.Equal(DeviceConnectionState.Online, app.Live.Device(device.Id).State);

        await app.Engine.PostAsync(new StatusFrame(Board, DateTime.UtcNow, false, "lastWill"));
        await TestHost.Until(() => app.Live.Device(device.Id).State == DeviceConnectionState.Offline);
        Assert.False(app.Live.Variable(id)!.IsCurrent);
    }

    [Fact]
    public async Task Contador_ignora_duplicadas_cobre_desconexao_e_trata_reinicio()
    {
        await using var app = await TestHost.StartAsync();
        var device = await app.AddPairedAsync(Board, d => Mode(d, new DigitalSettings { Mode = DigitalMode.Counter, Factor = 2, InitialValue = 10 }));
        var id = V(device, "DI1").Id;
        double Total() => app.Live.Variable(id)?.Counter?.Total ?? -1;

        await app.Engine.PostAsync(Frame(1, count: 1000));
        await app.Engine.PostAsync(Frame(2, count: 1010));
        await app.Engine.PostAsync(Frame(2, count: 1010));
        await TestHost.Until(() => Total() == 10 + 10 * 2);
        await TestHost.Until(() => app.Live.Device(device.Id).DuplicateMessages == 1);

        await app.Engine.PostAsync(new StatusFrame(Board, DateTime.UtcNow, false, null));
        await app.Engine.PostAsync(Frame(50, count: 1060)); // 50 pulsos aconteceram sem comunicação
        await TestHost.Until(() => Total() == 10 + 60 * 2);
        Assert.Equal(47, app.Live.Device(device.Id).MissedMessages);

        await app.Engine.PostAsync(Frame(1, boot: "b2", count: 5));
        await TestHost.Until(() => Total() == 10 + 65 * 2);
        Assert.Equal(1, app.Live.Device(device.Id).Restarts);

        await app.Engine.PostAsync(Frame(49, count: 1059)); // mensagem do boot anterior, fora de ordem
        await TestHost.Until(() => app.Live.Device(device.Id).LateMessages == 1);
        Assert.Equal(10 + 65 * 2, Total());

        await app.Engine.ResetCounterAsync(id);
        Assert.Equal(10, Total());
        await app.Engine.PostAsync(Frame(2, boot: "b2", count: 8));
        await TestHost.Until(() => Total() == 10 + 3 * 2);
    }

    [Fact]
    public async Task Totais_sobrevivem_ao_reinicio_do_aplicativo_sem_perder_pulsos()
    {
        var folder = Directory.CreateTempSubdirectory("insight-tests-").FullName;
        int id;
        await using (var app = await TestHost.StartAsync(folder))
        {
            var device = await app.AddPairedAsync(Board, d => Mode(d, new DigitalSettings { Mode = DigitalMode.Counter }));
            id = V(device, "DI1").Id;
            await app.Engine.PostAsync(Frame(1, count: 100));
            await app.Engine.PostAsync(Frame(2, count: 130));
            await TestHost.Until(() => app.Live.Variable(id)?.Counter?.Total == 30);
        }
        await using (var app = await TestHost.StartAsync(folder))
        {
            await app.Engine.PostAsync(Frame(900, count: 175));
            await TestHost.Until(() => app.Live.Variable(id)?.Counter?.Total == 75);
            Assert.Equal(75, app.Live.Variable(id)!.Counter!.Month);
        }
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task Horimetro_usa_tempo_do_firmware_e_conta_partidas()
    {
        await using var app = await TestHost.StartAsync();
        var device = await app.AddPairedAsync(Board, d => Mode(d, new DigitalSettings { Mode = DigitalMode.HourMeter, MaintenanceHours = 1 }));
        var id = V(device, "DI1").Id;
        var t = DateTime.UtcNow.AddSeconds(-40);
        await app.Engine.PostAsync(Frame(1, t, di1: false, runtime: 5000));
        await app.Engine.PostAsync(Frame(2, t.AddSeconds(10), di1: true, runtime: 5000));
        await app.Engine.PostAsync(Frame(3, t.AddSeconds(30), di1: true, runtime: 5020));
        await app.Engine.PostAsync(Frame(4, t.AddSeconds(35), di1: false, runtime: 5024));
        await TestHost.Until(() => app.Live.Variable(id)?.HourMeter?.TotalOn.TotalSeconds == 24);
        var stats = app.Live.Variable(id)!.HourMeter!;
        Assert.Equal(1, stats.Starts);
        Assert.Equal(TimeSpan.FromSeconds(24), stats.LastOperation);
        Assert.Equal(TimeSpan.FromSeconds(24), stats.AverageOperation);
        Assert.Equal(1 - 24 / 3600.0, stats.HoursToMaintenance!.Value, 6);
        Assert.InRange(stats.TotalOff.TotalSeconds, 10, 11.5);

        await app.Engine.RegisterMaintenanceAsync(id);
        Assert.Equal(1, app.Live.Variable(id)!.HourMeter!.HoursToMaintenance);
    }

    [Fact]
    public async Task Horimetro_sem_apoio_do_firmware_nao_inventa_tempo_durante_a_desconexao()
    {
        await using var app = await TestHost.StartAsync();
        var device = await app.AddPairedAsync(Board, d => Mode(d, new DigitalSettings { Mode = DigitalMode.HourMeter }));
        var id = V(device, "DI1").Id;
        var t = DateTime.UtcNow.AddSeconds(-50);
        await app.Engine.PostAsync(Frame(1, t, di1: true));
        await app.Engine.PostAsync(Frame(2, t.AddSeconds(5), di1: true));
        await app.Engine.PostAsync(new StatusFrame(Board, DateTime.UtcNow, false, null));
        await app.Engine.PostAsync(Frame(3, t.AddSeconds(40), di1: true));
        await app.Engine.PostAsync(Frame(4, t.AddSeconds(42), di1: true));
        await TestHost.Until(() => app.Live.Device(device.Id).Sequence == 4);
        Assert.Equal(7, app.Live.Variable(id)!.HourMeter!.TotalOn.TotalSeconds, 3);
    }

    [Fact]
    public async Task Historico_marca_interrupcao_sem_interpolar()
    {
        await using var app = await TestHost.StartAsync();
        var device = await app.AddPairedAsync(Board, d => V(d, "AI1").Configure("T", true, new AnalogSettings { ScaleMin = 0, ScaleMax = 160, IntervalSeconds = 1 }));
        var variable = V(device, "AI1");
        var t = DateTime.UtcNow.AddSeconds(-50);
        for (var i = 0; i < 5; i++) await app.Engine.PostAsync(Frame(i + 1, t.AddSeconds(i), ai1: 12 + i));
        await app.Engine.PostAsync(new StatusFrame(Board, DateTime.UtcNow, false, null));
        await app.Engine.PostAsync(Frame(10, t.AddSeconds(30), ai1: 4));
        await TestHost.Until(() => app.Live.Diagnostics.HistoryWritten >= 7);

        var series = await app.Get<HistoryService>().GetSeriesAsync(variable, t.AddSeconds(-1), DateTime.UtcNow);
        Assert.Equal([80, 90, 100, 110, 120, null, 0.0], series.Points.Select(p => p.Value));
        Assert.Equal((0.0, 120.0, 6L), (series.Stats.Minimum!.Value, series.Stats.Maximum!.Value, series.Stats.Records));
    }

    [Fact]
    public async Task Relogio_invalido_e_atraso_sao_sinalizados()
    {
        await using var app = await TestHost.StartAsync();
        var device = await app.AddPairedAsync(Board);
        var id = V(device, "AI1").Id;
        await app.Engine.PostAsync(Frame(1, clock: false));
        await TestHost.Until(() => app.Live.Variable(id)?.Quality == DataQuality.ClockUncertain);
        await app.Engine.PostAsync(Frame(2, DateTime.UtcNow.AddMinutes(-3)));
        await TestHost.Until(() => app.Live.Variable(id)?.Quality == DataQuality.Late);
        await app.Engine.PostAsync(Frame(3, ai1: 0));
        await TestHost.Until(() => app.Live.Variable(id)?.Quality == DataQuality.UnderRange);
    }

    [Fact]
    public async Task Alarme_e_gravado_reconhecido_e_normalizado()
    {
        await using var app = await TestHost.StartAsync();
        var device = await app.AddPairedAsync(Board);
        var alarms = app.Get<AlarmService>();
        await alarms.SaveRuleAsync(new AlarmRule { Name = "Corrente alta", Type = AlarmType.AboveLimit, VariableId = V(device, "AI1").Id, Threshold = 15 });

        await app.Engine.PostAsync(Frame(1, ai1: 16));
        await TestHost.Until(() => app.Live.PendingAlarms is [{ Id: > 0, IsActive: true }]);
        await app.Engine.PostAsync(Frame(2, ai1: 12));
        await TestHost.Until(() => app.Live.PendingAlarms is [{ IsActive: false }]);
        await alarms.AcknowledgeAsync(app.Live.PendingAlarms);
        Assert.Empty(app.Live.PendingAlarms);

        var stored = Assert.Single(await alarms.QueryEventsAsync(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow, 0, 10));
        Assert.Equal("Administrador", stored.AcknowledgedBy);
        Assert.NotNull(stored.NormalizedAtUtc);
        Assert.Contains("16", stored.Detail);
    }
}

public class StoragePolicyTests
{
    private static readonly DateTime T0 = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static int Stored(AnalogSettings settings, params double[] values)
    {
        var policy = new AnalogStoragePolicy();
        return values.Where((v, i) => policy.ShouldStore(settings, T0.AddSeconds(i), v, DataQuality.Good)).Count();
    }

    [Fact]
    public void Cada_modo_grava_apenas_o_necessario()
    {
        double[] values = [10, 10, 10.001, 10.2, 10.9, 11, 11, 11, 11, 11];
        Assert.Equal(2, Stored(new AnalogSettings { StorageMode = StorageMode.Interval, IntervalSeconds = 5 }, values));
        Assert.Equal(4, Stored(new AnalogSettings { StorageMode = StorageMode.OnChange, Decimals = 1 }, values));
        Assert.Equal(2, Stored(new AnalogSettings { StorageMode = StorageMode.Deadband, Deadband = 0.5 }, values));
        Assert.Equal(0, Stored(new AnalogSettings { HistoryEnabled = false }, values));
    }

    [Fact]
    public void Mudanca_de_qualidade_sempre_e_gravada()
    {
        var policy = new AnalogStoragePolicy();
        var settings = new AnalogSettings { IntervalSeconds = 3600 };
        Assert.True(policy.ShouldStore(settings, T0, 1, DataQuality.Good));
        Assert.True(policy.ShouldStore(settings, T0.AddSeconds(1), 1, DataQuality.OverRange));
        Assert.False(policy.ShouldStore(settings, T0.AddSeconds(2), 1, DataQuality.OverRange));
    }

    [Fact]
    public void Decimador_preserva_extremos_e_interrupcoes()
    {
        var decimator = new SeriesDecimator(T0, T0.AddSeconds(1000), 10);
        for (var i = 0; i < 1000; i++) decimator.Add(T0.AddSeconds(i), i == 555 ? 99 : i == 700 ? null : 1);
        var points = decimator.Finish();
        Assert.True(points.Count < 50);
        Assert.Contains(points, p => p.Value == 99 && p.Utc == T0.AddSeconds(555));
        Assert.Single(points, p => p.Value is null);
    }
}
