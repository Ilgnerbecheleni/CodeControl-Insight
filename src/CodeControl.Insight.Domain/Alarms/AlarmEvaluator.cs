using CodeControl.Insight.Domain.Acquisition;

namespace CodeControl.Insight.Domain.Alarms;

public enum AlarmTransition
{
    None,
    Activated,
    Normalized
}

/// <summary>
/// Avalia uma regra ao longo do tempo aplicando histerese e atrasos. É lógica pura: recebe o instante
/// como parâmetro e não conhece banco, relógio ou interface, por isso é simples de testar.
/// </summary>
public sealed class AlarmEvaluator(AlarmRule rule, bool isActive = false)
{
    private DateTime? _pendingSince;

    public AlarmRule Rule { get; } = rule;
    public bool IsActive { get; private set; } = isActive;

    public AlarmTransition Evaluate(VariableSnapshot? variable, DeviceSnapshot device, DateTime nowUtc)
    {
        // null = sem informação confiável. O alarme conserva o estado em vez de adivinhar.
        var condition = Condition(variable, device, nowUtc);
        if (condition is null || condition == IsActive)
        {
            _pendingSince = null;
            return AlarmTransition.None;
        }

        _pendingSince ??= nowUtc;
        var delay = condition.Value ? Rule.ActivationDelaySeconds : Rule.NormalizationDelaySeconds;
        if (nowUtc - _pendingSince.Value < TimeSpan.FromSeconds(delay)) return AlarmTransition.None;

        _pendingSince = null;
        IsActive = condition.Value;
        return IsActive ? AlarmTransition.Activated : AlarmTransition.Normalized;
    }

    private bool? Condition(VariableSnapshot? v, DeviceSnapshot device, DateTime nowUtc)
    {
        switch (Rule.Type)
        {
            case AlarmType.DeviceOffline:
                return device.State switch
                {
                    DeviceConnectionState.Offline => true,
                    DeviceConnectionState.Online => false,
                    _ => null
                };
            case AlarmType.NoUpdate:
                return v?.ReceivedUtc is { } received ? (nowUtc - received).TotalSeconds > Rule.Threshold : null;
        }

        if (v is null || !v.Quality.IsUsable()) return null;
        var limit = Rule.Threshold ?? 0;
        return Rule.Type switch
        {
            AlarmType.AboveLimit when v.Value is { } x => IsActive ? x > limit - Rule.Hysteresis : x > limit,
            AlarmType.BelowLimit when v.Value is { } x => IsActive ? x < limit + Rule.Hysteresis : x < limit,
            AlarmType.CounterAbove when v.Counter is { } c => c.Total > limit,
            AlarmType.GoalReached when v.Counter is { DailyGoal: { } goal } c => c.Today >= goal,
            AlarmType.Maintenance when v.HourMeter is { HoursToMaintenance: { } hours } => hours <= 0,
            AlarmType.StateChange when v.State is { } state => state == Rule.TriggerState,
            _ => null
        };
    }
}
