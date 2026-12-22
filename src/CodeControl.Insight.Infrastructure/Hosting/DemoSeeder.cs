using System.Net;
using System.Net.Sockets;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Communication.Simulation;
using CodeControl.Insight.Dashboards;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.History;
using CodeControl.Insight.Domain.Security;

namespace CodeControl.Insight.Infrastructure.Hosting;

/// <summary>
/// Prepara o banco exclusivo da demonstração: duas placas simuladas já configuradas e uma terceira livre,
/// para experimentar o pareamento.
/// </summary>
public sealed class DemoSeeder(
    IDeviceRepository devices, IAlarmRepository alarms, IDashboardRepository dashboards, IUserRepository users,
    IHistoryStore history, ISettingsStore settings, ISimulator simulator, SessionService session, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task PrepareAsync(CancellationToken ct)
    {
        // Somente neste computador e em porta livre, para não disputar com a instalação real.
        await settings.SaveAsync(settings.Get<InternalBrokerSettings>() with { Enabled = true, ListenMode = BrokerListenMode.ThisComputer, UseTls = false, Port = FreePort() }, ct);
        if ((await users.ListAsync(ct)).Count == 0)
            await users.SaveAsync(new User { UserName = "demonstracao", DisplayName = "Demonstração", Role = UserRole.Administrator, CreatedAtUtc = Now }, ct);
        if ((await devices.ListAsync(ct)).Count == 0) await SeedAsync(ct);
        session.SignIn((await users.ListAsync(ct))[0]);

        foreach (var variable in (await devices.ListAsync(ct)).Where(d => d.HardwareId is not null).SelectMany(d => d.Variables.Select(v => (d.HardwareId, Variable: v))))
        {
            if (variable.Variable.Type == VariableType.Counter) simulator.SetPulseRate(variable.HardwareId!, variable.Variable.Channel, 40);
            if (variable.Variable.Type == VariableType.HourMeter) simulator.SetDigital(variable.HardwareId!, variable.Variable.Channel, true);
        }
    }

    private async Task SeedAsync(CancellationToken ct)
    {
        var pumps = Device.Create("Casa de bombas", "Utilidades", Now);
        Analog(pumps, "AI1", "Nível do reservatório", "Nível", "L", 0, 5000, 0, low: 1200);
        Analog(pumps, "AI2", "Pressão da linha", "Pressão", "bar", 0, 10, 2);
        Analog(pumps, "AI3", "Vazão de recalque", "Vazão", "m³/h", 0, 60, 1);
        Analog(pumps, "AI4", "Temperatura do motor", "Temperatura", "°C", 0, 120, 1, high: 95);
        Digital(pumps, "DI1", "Bomba principal", new DigitalSettings { Mode = DigitalMode.HourMeter, ActiveText = "Ligada", InactiveText = "Desligada", MaintenanceHours = 500 });
        Digital(pumps, "DI2", "Hidrômetro", new DigitalSettings { Mode = DigitalMode.Counter, Factor = 10, Unit = "L" });
        Digital(pumps, "DI3", "Porta do painel", new DigitalSettings { ActiveText = "Aberta", InactiveText = "Fechada", ActiveColor = "#D97706" });
        Digital(pumps, "DI4", "Falha do inversor", new DigitalSettings { ActiveText = "Falha", InactiveText = "Normal", ActiveColor = "#DC2626", InactiveColor = "#0F766E" });
        pumps.Pair("CC-SIM-0001", "1.0.0-sim", Now);
        await devices.AddAsync(pumps, ct);

        var line = Device.Create("Linha de envase", "Produção", Now);
        Analog(line, "AI1", "Temperatura do produto", "Temperatura", "°C", 0, 100, 1);
        Analog(line, "AI2", "Corrente do motor", "Corrente", "A", 0, 50, 1);
        Digital(line, "DI1", "Garrafas envasadas", new DigitalSettings { Mode = DigitalMode.Counter, Unit = "un", DailyGoal = 5000 });
        Digital(line, "DI2", "Esteira", new DigitalSettings { Mode = DigitalMode.HourMeter, ActiveText = "Em operação", InactiveText = "Parada", MaintenanceHours = 250 });
        line.Pair("CC-SIM-0002", "1.0.0-sim", Now);
        await devices.AddAsync(line, ct);

        await AddRule(pumps, "AI1", AlarmType.BelowLimit, "Nível do reservatório abaixo do limite", 1200, AlarmPriority.High, true);
        await AddRule(pumps, "AI4", AlarmType.AboveLimit, "Temperatura do motor acima do limite", 95, AlarmPriority.High, true);
        await AddRule(pumps, "DI4", AlarmType.StateChange, "Falha do inversor", null, AlarmPriority.High, false);
        foreach (var device in new[] { pumps, line })
            await alarms.SaveRuleAsync(new AlarmRule { Name = $"{device.Name} sem comunicação", Type = AlarmType.DeviceOffline, DeviceId = device.Id, Priority = AlarmPriority.Medium }, ct);

        await AddDashboard("Reservatório e bombas", "pumps", true, new() { ["p1"] = V(pumps, "AI2"), ["f1"] = V(pumps, "AI3"), ["m1"] = V(pumps, "DI1") });
        await AddDashboard("Produção do envase", "production", false, new() { ["c1"] = V(line, "DI1"), ["m1"] = V(line, "DI2") });
        await history.WriteAsync([PastDay([(pumps, 1), (line, 2)])], HistoryDestination.LocalOnly, ct);

        Task AddRule(Device device, string channel, AlarmType type, string name, double? limit, AlarmPriority priority, bool fromLimits)
        {
            var variable = V(device, channel);
            return alarms.SaveRuleAsync(new AlarmRule
            {
                Name = name,
                Type = type,
                DeviceId = device.Id,
                VariableId = variable.Id,
                Threshold = limit,
                Priority = priority,
                Hysteresis = fromLimits ? (variable.Analog!.ScaleMax - variable.Analog.ScaleMin) * 0.01 : 0,
                IsFromVariableLimits = fromLimits
            }, ct);
        }

        Task AddDashboard(string name, string template, bool home, Dictionary<string, Variable> slots) =>
            dashboards.SaveAsync(new Dashboard { Name = name, IsHome = home, CreatedAtUtc = Now, Widgets = DashboardTemplates.Items.First(t => t.Key == template).Build(slots) }, ct);
    }

    /// <summary>Último dia simulado, com os mesmos sinais das placas virtuais, para os gráficos não começarem vazios.</summary>
    private HistoryBatch PastDay((Device Device, int Seed)[] boards)
    {
        var (from, to) = (Now.AddDays(-1), Now.AddSeconds(-5));
        var (samples, events, periods, states) = (new List<AnalogSample>(), new List<DigitalEvent>(), new List<PeriodTotal>(), new List<VariableState>());
        foreach (var (device, seed) in boards)
        {
            for (var i = 0; i < 4; i++)
            {
                var variable = V(device, $"AI{i + 1}");
                for (var at = from; at < to; at = at.AddSeconds(30))
                {
                    var raw = Math.Round(SimulatedBoard.AutomaticSignal(new DateTimeOffset(at).ToUnixTimeMilliseconds() / 1000.0, i, seed), 3);
                    samples.Add(new(variable.Id, at, at, raw, variable.Analog!.Convert(raw), DataQuality.Good));
                }
            }
            foreach (var variable in device.Variables.Where(v => v.Type == VariableType.Discrete))
            {
                events.Add(new(variable.Id, from, from, false, DataQuality.Good));
                // Só a porta muda de estado: aberta por dez minutos a cada cinco horas.
                if (variable.Name != "Porta do painel") continue;
                for (var at = from.AddHours(2); at < to.AddMinutes(-10); at = at.AddHours(5))
                {
                    events.Add(new(variable.Id, at, at, true, DataQuality.Good));
                    events.Add(new(variable.Id, at.AddMinutes(10), at.AddMinutes(10), false, DataQuality.Good));
                }
            }
            foreach (var variable in device.Variables.Where(v => v.Type is VariableType.Counter or VariableType.HourMeter))
            {
                var isCounter = variable.Type == VariableType.Counter;
                var state = new VariableState { VariableId = variable.Id, Mode = variable.Digital!.Mode };
                if (!isCounter) events.Add(new(variable.Id, from, from, true, DataQuality.Good));
                for (var bucket = PeriodBucket.StartOf(from); bucket < PeriodBucket.StartOf(to); bucket = bucket.AddMinutes(15))
                {
                    // Ritmo que varia ao longo do dia, com uma parada curta a cada quatro horas nos horímetros.
                    var slot = (int)(bucket.Ticks / TimeSpan.FromMinutes(15).Ticks);
                    var stopped = !isCounter && slot % 16 == 0;
                    var total = new PeriodTotal(variable.Id, bucket)
                    {
                        Pulses = isCounter ? 600 + (long)(180 * Math.Sin(slot / 9.0)) : 0,
                        RunSeconds = isCounter ? 0 : stopped ? 300 : 900,
                        OffSeconds = stopped ? 600 : 0,
                        Starts = stopped ? 1 : 0
                    };
                    periods.Add(total);
                    if (stopped && bucket > from)
                    {
                        events.Add(new(variable.Id, bucket, bucket, false, DataQuality.Good));
                        events.Add(new(variable.Id, bucket.AddMinutes(10), bucket.AddMinutes(10), true, DataQuality.Good));
                    }
                    state.Pulses += total.Pulses;
                    state.Events += total.Pulses;
                    state.RunSeconds += total.RunSeconds;
                    state.OffSeconds += total.OffSeconds;
                    state.Starts += total.Starts;
                }
                if (isCounter) (state.FirstEventUtc, state.LastEventUtc) = (from, to);
                states.Add(state);
            }
        }
        return new HistoryBatch { Analog = samples, Digital = events, Periods = periods, States = states };
    }

    private static Variable V(Device device, string channel) => device.Variables.Single(v => v.Channel == channel);

    private static void Analog(Device device, string channel, string name, string quantity, string unit, double min, double max, int decimals, double? low = null, double? high = null) =>
        V(device, channel).Configure(name, true, new AnalogSettings
        {
            Quantity = quantity, Unit = unit, ScaleMin = min, ScaleMax = max, Decimals = decimals, IntervalSeconds = 5, LowLimit = low, HighLimit = high
        });

    private static void Digital(Device device, string channel, string name, DigitalSettings settings) => V(device, channel).Configure(name, true, settings);

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
