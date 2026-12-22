using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Domain.Acquisition;

public sealed record CounterStats(
    double Total,
    double Today,
    double Shift,
    double Month,
    double LastHour,
    string ShiftName,
    double? DailyGoal,
    DateTime? LastEventUtc,
    TimeSpan? AverageBetweenEvents);

public sealed record HourMeterStats(
    TimeSpan TotalOn,
    TimeSpan TodayOn,
    TimeSpan TotalOff,
    long Starts,
    TimeSpan? LastOperation,
    TimeSpan? AverageOperation,
    double? HoursToMaintenance);

/// <summary>Retrato imutável de uma variável, publicado pela aquisição e lido livremente pela interface.</summary>
public sealed record VariableSnapshot(int VariableId, Guid DeviceId, VariableType Type)
{
    /// <summary>Valor bruto recebido: mA na analógica, contagem ou segundos do firmware na digital.</summary>
    public double? Raw { get; init; }

    /// <summary>Valor convertido: engenharia, total do contador ou horas do horímetro.</summary>
    public double? Value { get; init; }
    public bool? State { get; init; }
    public DataQuality Quality { get; init; } = DataQuality.NoData;
    public DateTime? SourceUtc { get; init; }
    public DateTime? ReceivedUtc { get; init; }
    public CounterStats? Counter { get; init; }
    public HourMeterStats? HourMeter { get; init; }

    /// <summary>Falso quando o dispositivo está offline: o valor guardado é o último conhecido, não uma leitura atual.</summary>
    public bool IsCurrent => Quality is not (DataQuality.Offline or DataQuality.NoData or DataQuality.Invalid);
}

public enum DeviceConnectionState
{
    NotPaired,
    WaitingData,
    Online,
    Offline
}

public sealed record DeviceSnapshot(Guid DeviceId, DeviceConnectionState State)
{
    public DateTime? LastSeenUtc { get; init; }
    public int? Rssi { get; init; }
    public long? UptimeSeconds { get; init; }
    public string? BootId { get; init; }
    public long? Sequence { get; init; }
    public long DuplicateMessages { get; init; }
    public long LateMessages { get; init; }
    public long MissedMessages { get; init; }
    public long Restarts { get; init; }
}
