using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Application.Acquisition;

/// <summary>Estado de aquisição de uma placa: ordem das mensagens, duplicidade, atraso e comunicação.</summary>
internal sealed class DeviceRuntime(Device device, DateTime startedUtc)
{
    private const int SequenceWindow = 512;
    private const int BootMemory = 8;
    private static readonly DateTime EarliestValidClock = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly HashSet<long> _recent = [];
    private readonly Queue<long> _recentOrder = [];
    private readonly Queue<string> _oldBoots = [];
    private DateTime _waitingSince = startedUtc;

    public Device Device { get; set; } = device;
    public Dictionary<int, VariableRuntime> Variables { get; } = [];
    public DeviceSnapshot Snapshot { get; private set; } =
        new(device.Id, device.IsPaired ? DeviceConnectionState.WaitingData : DeviceConnectionState.NotPaired);

    /// <summary>Processa a telemetria. Devolve falso quando a mensagem é duplicada.</summary>
    public bool Process(TelemetryFrame frame, AcquisitionSettings settings, HistoryCollector history)
    {
        var outOfOrder = false;
        if (frame.Sequence is { } sequence)
        {
            if (frame.BootId is not null && _oldBoots.Contains(frame.BootId))
            {
                outOfOrder = true;
            }
            else if (Snapshot.BootId != frame.BootId)
            {
                if (Snapshot.BootId is { } old)
                {
                    _oldBoots.Enqueue(old);
                    if (_oldBoots.Count > BootMemory) _oldBoots.Dequeue();
                    Snapshot = Snapshot with { Restarts = Snapshot.Restarts + 1 };
                }
                _recent.Clear();
                _recentOrder.Clear();
            }
            else if (_recent.Contains(sequence))
            {
                Snapshot = Snapshot with { DuplicateMessages = Snapshot.DuplicateMessages + 1 };
                return false;
            }
            else if (Snapshot.Sequence is { } last)
            {
                outOfOrder = sequence < last;
                if (sequence > last + 1) Snapshot = Snapshot with { MissedMessages = Snapshot.MissedMessages + sequence - last - 1 };
            }

            if (_recent.Add(sequence)) _recentOrder.Enqueue(sequence);
            if (_recentOrder.Count > SequenceWindow) _recent.Remove(_recentOrder.Dequeue());
        }

        var (utc, quality) = ResolveClock(frame, settings);
        if (outOfOrder) quality = DataQuality.Late;
        if (quality == DataQuality.Late) Snapshot = Snapshot with { LateMessages = Snapshot.LateMessages + 1 };

        var context = new FrameContext(frame, utc, quality, outOfOrder, settings);
        foreach (var variable in Variables.Values)
            if (variable.Variable.IsEnabled)
                variable.Process(context, history);

        if (outOfOrder) return true;
        Snapshot = Snapshot with
        {
            State = DeviceConnectionState.Online,
            LastSeenUtc = frame.ReceivedUtc,
            Rssi = frame.Rssi ?? Snapshot.Rssi,
            UptimeSeconds = frame.UptimeSeconds ?? Snapshot.UptimeSeconds,
            BootId = frame.BootId,
            Sequence = frame.Sequence
        };
        return true;
    }

    private static (DateTime, DataQuality) ResolveClock(TelemetryFrame frame, AcquisitionSettings settings)
    {
        if (frame.SourceUtc is not { } source || source < EarliestValidClock || source > frame.ReceivedUtc.AddMinutes(5))
            return (frame.ReceivedUtc, DataQuality.ClockUncertain);
        return (source, (frame.ReceivedUtc - source).TotalSeconds > settings.LateThresholdSeconds ? DataQuality.Late : DataQuality.Good);
    }

    public void CheckTimeout(DateTime nowUtc, AcquisitionSettings settings, HistoryCollector history)
    {
        if (!Device.IsPaired || Snapshot.State == DeviceConnectionState.Offline) return;
        var reference = Snapshot.State == DeviceConnectionState.Online ? Snapshot.LastSeenUtc!.Value : _waitingSince;
        if ((nowUtc - reference).TotalSeconds > settings.OfflineTimeoutSeconds) GoOffline(nowUtc, history);
    }

    public void GoOffline(DateTime nowUtc, HistoryCollector history)
    {
        if (!Device.IsPaired) return;
        foreach (var variable in Variables.Values) variable.MarkOffline(Snapshot.LastSeenUtc ?? nowUtc, nowUtc, history);
        Snapshot = Snapshot with { State = DeviceConnectionState.Offline };
    }

    /// <summary>Aplica um cadastro alterado sem perder os acumuladores em memória.</summary>
    public void Update(Device device, DateTime nowUtc)
    {
        if (device.HardwareId != Device.HardwareId)
        {
            Snapshot = new(device.Id, device.IsPaired ? DeviceConnectionState.WaitingData : DeviceConnectionState.NotPaired);
            _waitingSince = nowUtc;
            _recent.Clear();
            _recentOrder.Clear();
            _oldBoots.Clear();
        }
        Device = device;
    }
}
