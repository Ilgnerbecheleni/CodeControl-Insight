using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.History;

namespace CodeControl.Insight.Application.Acquisition;

/// <summary>Contexto comum às variáveis de uma mesma mensagem.</summary>
internal readonly record struct FrameContext(TelemetryFrame Frame, DateTime Utc, DataQuality Quality, bool OutOfOrder, AcquisitionSettings Settings);

/// <summary>Coleta o que precisa ser gravado no próximo ciclo de persistência.</summary>
internal sealed class HistoryCollector
{
    public List<AnalogSample> Analog { get; } = [];
    public List<DigitalEvent> Digital { get; } = [];
}

internal abstract class VariableRuntime(Variable variable)
{
    public Variable Variable { get; set; } = variable;
    public VariableSnapshot Snapshot { get; protected set; } = new(variable.Id, variable.DeviceId, variable.Type);

    public abstract void Process(in FrameContext context, HistoryCollector history);
    public abstract void MarkOffline(DateTime lastSeenUtc, DateTime nowUtc, HistoryCollector history);

    /// <summary>Atualiza totais que dependem do relógio, como a virada do dia.</summary>
    public virtual void Refresh(DateTime nowUtc, AcquisitionSettings settings) { }

    public static VariableRuntime Create(Variable variable, VariableState? state, IEnumerable<PeriodTotal> periods, TimeProvider clock) =>
        variable.Kind == ChannelKind.Analog
            ? new AnalogRuntime(variable)
            : new DigitalRuntime(variable, state ?? new VariableState { VariableId = variable.Id, Mode = variable.Digital!.Mode }, periods, clock);
}

internal sealed class AnalogRuntime(Variable variable) : VariableRuntime(variable)
{
    private readonly AnalogStoragePolicy _policy = new();

    public override void Process(in FrameContext context, HistoryCollector history)
    {
        if (!context.Frame.Analog.TryGetValue(Variable.Channel, out var raw)) return;

        var settings = Variable.Analog!;
        var quality = raw is { } milliamps ? settings.Classify(milliamps) : DataQuality.Invalid;
        if (quality == DataQuality.Good) quality = context.Quality;
        double? value = quality == DataQuality.Invalid ? null : settings.Convert(raw!.Value);

        if (_policy.ShouldStore(settings, context.Utc, value, quality))
            history.Analog.Add(new(Variable.Id, context.Utc, context.Frame.ReceivedUtc, raw, value, quality));
        if (context.OutOfOrder) return;

        Snapshot = new(Variable.Id, Variable.DeviceId, VariableType.Analog)
        {
            Raw = raw,
            Value = value,
            Quality = quality,
            SourceUtc = context.Utc,
            ReceivedUtc = context.Frame.ReceivedUtc
        };
    }

    public override void MarkOffline(DateTime lastSeenUtc, DateTime nowUtc, HistoryCollector history)
    {
        if (Snapshot.Quality is DataQuality.Offline or DataQuality.NoData) return;
        var at = Later(Snapshot.SourceUtc ?? lastSeenUtc);
        if (_policy.ShouldStore(Variable.Analog!, at, null, DataQuality.Offline))
            history.Analog.Add(new(Variable.Id, at, nowUtc, null, null, DataQuality.Offline));
        Snapshot = Snapshot with { Quality = DataQuality.Offline };
    }

    // O marcador fica logo após a última leitura: é a partir dali que não se sabe mais o valor.
    private static DateTime Later(DateTime utc) => utc.AddMilliseconds(1);
}

internal sealed class DigitalRuntime : VariableRuntime
{
    private readonly PeriodLedger _ledger;
    private readonly TimeProvider _clock;
    private bool _stateDirty;

    public DigitalRuntime(Variable variable, VariableState state, IEnumerable<PeriodTotal> periods, TimeProvider clock) : base(variable)
    {
        State = state;
        _clock = clock;
        _ledger = new PeriodLedger(periods);
    }

    public VariableState State { get; }
    private DigitalSettings Settings => Variable.Digital!;

    public override void Process(in FrameContext context, HistoryCollector history)
    {
        if (context.OutOfOrder) return;
        var frame = context.Frame;
        var channel = Variable.Channel;
        if (!frame.Digital.TryGetValue(channel, out var electrical)) return;
        if (electrical is not { } level)
        {
            Snapshot = Snapshot with { Quality = DataQuality.Invalid, State = null, ReceivedUtc = frame.ReceivedUtc, SourceUtc = context.Utc };
            return;
        }

        if (State.Mode != Settings.Mode)
        {
            // Ao trocar de modo, o acumulado atual do firmware vira a nova referência.
            State.Mode = Settings.Mode;
            State.LastPulses = null;
            State.LastRuntimeSeconds = null;
            State.LastMessageUtc = null;
        }

        var active = level != Settings.Invert;
        var previous = State.State;
        var continuous = Snapshot.IsCurrent;
        var sameBoot = State.BootId is not null && State.BootId == frame.BootId;

        if (Settings.Mode == DigitalMode.Counter) Count(context, previous, active, continuous, sameBoot);
        if (Settings.Mode == DigitalMode.HourMeter) Measure(context, previous, active, continuous, sameBoot);

        if (previous != active || !continuous)
        {
            // Com histórico habilitado, registra a mudança e também o primeiro estado após uma interrupção.
            if (Settings.HistoryEnabled && Settings.Mode != DigitalMode.Counter)
                history.Digital.Add(new(Variable.Id, context.Utc, frame.ReceivedUtc, active, context.Quality));
        }
        if (previous != active) State.StateSinceUtc = context.Utc;

        State.State = active;
        State.BootId = frame.BootId;
        State.LastMessageUtc = context.Utc;
        _stateDirty = true;

        Snapshot = new(Variable.Id, Variable.DeviceId, Variable.Type)
        {
            State = active,
            Raw = Settings.Mode switch
            {
                DigitalMode.Counter => State.LastPulses,
                DigitalMode.HourMeter => State.LastRuntimeSeconds,
                _ => level ? 1 : 0
            },
            Quality = context.Quality,
            SourceUtc = context.Utc,
            ReceivedUtc = frame.ReceivedUtc
        };
        Refresh(_clock.GetUtcNow().UtcDateTime, context.Settings);
    }

    private void Count(in FrameContext context, bool? previous, bool active, bool continuous, bool sameBoot)
    {
        long delta;
        if (context.Frame.Counters.TryGetValue(Variable.Channel, out var pulses))
        {
            delta = PulseCounter.Delta(State.LastPulses, pulses, sameBoot);
            State.LastPulses = pulses;
        }
        else
        {
            // Placa sem contador próprio: só é possível contar as transições observadas nas mensagens.
            delta = continuous && previous is { } before && before != active && Settings.Edge switch
            {
                CountEdge.Rising => active,
                CountEdge.Falling => !active,
                _ => true
            } ? 1 : 0;
        }

        if (delta <= 0) return;
        State.Pulses += delta;
        State.Events += delta;
        State.FirstEventUtc ??= context.Utc;
        State.LastEventUtc = context.Utc;
        _ledger.Add(Variable.Id, context.Utc, delta, 0, 0, 0);
    }

    private void Measure(in FrameContext context, bool? previous, bool active, bool continuous, bool sameBoot)
    {
        var elapsed = State.LastMessageUtc is { } last ? Math.Max(0, (context.Utc - last).TotalSeconds) : 0;
        double run, off;

        // O tempo do firmware mede o nível elétrico; com inversão lógica ele não representa "ligado".
        if (!Settings.Invert && context.Frame.RuntimeSeconds.TryGetValue(Variable.Channel, out var runtime))
        {
            run = PulseCounter.Delta(State.LastRuntimeSeconds, runtime, sameBoot: false);
            State.LastRuntimeSeconds = runtime;
            // O tempo desligado só é conhecido se a placa permaneceu energizada durante todo o intervalo.
            off = sameBoot || continuous ? Math.Max(0, elapsed - run) : 0;
            // O contador do firmware anda em segundos inteiros; ligado de forma contínua não gera tempo desligado.
            if (previous == true && active && off < 1.5) off = 0;
        }
        else
        {
            // Sem apoio do firmware, só conta o tempo entre leituras consecutivas, nunca o período sem comunicação.
            var known = continuous ? elapsed : 0;
            run = previous == true ? known : 0;
            off = previous == false ? known : 0;
        }

        long starts = 0;
        if (previous == false && active)
        {
            starts = 1;
            State.CurrentOperationSeconds = 0;
        }
        State.CurrentOperationSeconds += run;
        if (previous == true && !active)
        {
            State.LastOperationSeconds = State.CurrentOperationSeconds;
            State.CurrentOperationSeconds = 0;
        }

        State.RunSeconds += run;
        State.OffSeconds += off;
        State.Starts += starts;
        _ledger.Add(Variable.Id, context.Utc, 0, run, off, starts);
    }

    public override void Refresh(DateTime nowUtc, AcquisitionSettings settings)
    {
        if (Variable.Type == VariableType.Discrete || Snapshot.Quality == DataQuality.NoData) return;

        var zone = _clock.LocalTimeZone;
        var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone);
        var dayStart = LocalClock.ToUtc(local.Date, zone);

        if (Variable.Type == VariableType.Counter)
        {
            var (shift, shiftStart) = settings.Schedule.Find(local);
            var factor = Settings.Factor;
            var total = Settings.InitialValue + State.Pulses * factor;
            Snapshot = Snapshot with
            {
                Value = total,
                Counter = new CounterStats(
                    total,
                    _ledger.Sum("day", dayStart, nowUtc).Pulses * factor,
                    _ledger.Sum("shift", LocalClock.ToUtc(shiftStart, zone), nowUtc).Pulses * factor,
                    _ledger.Sum("month", LocalClock.ToUtc(new DateTime(local.Year, local.Month, 1), zone), nowUtc).Pulses * factor,
                    _ledger.PulsesLastHour(nowUtc) * factor,
                    shift.Name,
                    Settings.DailyGoal,
                    State.LastEventUtc,
                    State is { Events: > 1, FirstEventUtc: { } first, LastEventUtc: { } last }
                        ? (last - first) / (State.Events - 1)
                        : null)
            };
        }
        else
        {
            Snapshot = Snapshot with
            {
                Value = State.RunSeconds / 3600,
                HourMeter = new HourMeterStats(
                    TimeSpan.FromSeconds(State.RunSeconds),
                    TimeSpan.FromSeconds(_ledger.Sum("day", dayStart, nowUtc).RunSeconds),
                    TimeSpan.FromSeconds(State.OffSeconds),
                    State.Starts,
                    State.LastOperationSeconds is { } s ? TimeSpan.FromSeconds(s) : null,
                    State.Starts > 0 ? TimeSpan.FromSeconds(State.RunSeconds / State.Starts) : null,
                    Settings.MaintenanceHours - (State.RunSeconds - State.MaintenanceBaseSeconds) / 3600)
            };
        }
    }

    public override void MarkOffline(DateTime lastSeenUtc, DateTime nowUtc, HistoryCollector history)
    {
        if (Snapshot.Quality is DataQuality.Offline or DataQuality.NoData) return;
        if (Settings.HistoryEnabled && Settings.Mode != DigitalMode.Counter)
            history.Digital.Add(new(Variable.Id, (Snapshot.SourceUtc ?? lastSeenUtc).AddMilliseconds(1), nowUtc, null, DataQuality.Offline));
        Snapshot = Snapshot with { Quality = DataQuality.Offline };
    }

    public void MarkStateDirty() => _stateDirty = true;

    public void TakePending(List<PeriodTotal> periods, List<VariableState> states, DateTime trimBeforeUtc)
    {
        periods.AddRange(_ledger.TakeDirty());
        if (_stateDirty) states.Add(State.Clone());
        _stateDirty = false;
        _ledger.Trim(trimBeforeUtc);
    }
}

internal static class LocalClock
{
    /// <summary>Converte horário local em UTC sem falhar em horários inexistentes na virada do horário de verão.</summary>
    public static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(15);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
}
