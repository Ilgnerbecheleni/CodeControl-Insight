using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Domain.Alarms;

public enum AlarmType
{
    AboveLimit,
    BelowLimit,
    StateChange,
    DeviceOffline,
    NoUpdate,
    GoalReached,
    CounterAbove,
    Maintenance
}

public enum AlarmPriority
{
    Low,
    Medium,
    High
}

public sealed class AlarmRule
{
    public int Id { get; private set; }
    public string Name { get; set; } = "";
    public AlarmType Type { get; set; }
    public AlarmPriority Priority { get; set; } = AlarmPriority.Medium;
    public Guid DeviceId { get; set; }
    public int? VariableId { get; set; }
    public double? Threshold { get; set; }
    public double Hysteresis { get; set; }
    public bool TriggerState { get; set; } = true;
    public int ActivationDelaySeconds { get; set; }
    public int NormalizationDelaySeconds { get; set; }
    public bool IsEnabled { get; set; } = true;

    /// <summary>Regra criada pelos limites do cadastro da variável; é mantida em sincronia com ele.</summary>
    public bool IsFromVariableLimits { get; set; }

    public bool NeedsVariable => Type != AlarmType.DeviceOffline;
    public bool NeedsThreshold => Type is AlarmType.AboveLimit or AlarmType.BelowLimit or AlarmType.CounterAbove or AlarmType.NoUpdate;

    public static bool Accepts(AlarmType type, VariableType variable) => type switch
    {
        AlarmType.AboveLimit or AlarmType.BelowLimit => variable == VariableType.Analog,
        AlarmType.StateChange => variable is VariableType.Discrete or VariableType.HourMeter,
        AlarmType.GoalReached or AlarmType.CounterAbove => variable == VariableType.Counter,
        AlarmType.Maintenance => variable == VariableType.HourMeter,
        AlarmType.NoUpdate => true,
        _ => false
    };

    public void Validate(Variable? variable)
    {
        var errors = new List<FieldError>();
        Name = (Name ?? "").Trim();
        if (Name.Length is 0 or > 120) errors.Add(new(nameof(Name), "Informe um nome de até 120 caracteres."));
        if (NeedsVariable && variable is null) errors.Add(new(nameof(VariableId), "Escolha a variável monitorada."));
        if (variable is not null && NeedsVariable && !Accepts(Type, variable.Type))
            errors.Add(new(nameof(VariableId), "Este tipo de alarme não se aplica à variável escolhida."));
        if (NeedsThreshold && (Threshold is not { } t || !double.IsFinite(t)))
            errors.Add(new(nameof(Threshold), "Informe o limite do alarme."));
        if (Type == AlarmType.NoUpdate && Threshold is < 5) errors.Add(new(nameof(Threshold), "Use pelo menos 5 segundos."));
        if (Type == AlarmType.GoalReached && variable is { Digital.DailyGoal: null })
            errors.Add(new(nameof(VariableId), "Defina a meta diária na configuração da variável."));
        if (Type == AlarmType.Maintenance && variable is { Digital.MaintenanceHours: null })
            errors.Add(new(nameof(VariableId), "Defina o intervalo de manutenção na configuração da variável."));
        if (!double.IsFinite(Hysteresis) || Hysteresis < 0) errors.Add(new(nameof(Hysteresis), "A histerese não pode ser negativa."));
        if (ActivationDelaySeconds is < 0 or > 86400) errors.Add(new(nameof(ActivationDelaySeconds), "Use de 0 a 86.400 segundos."));
        if (NormalizationDelaySeconds is < 0 or > 86400) errors.Add(new(nameof(NormalizationDelaySeconds), "Use de 0 a 86.400 segundos."));
        if (errors.Count > 0) throw new ValidationException(errors);
    }
}

public sealed class AlarmEvent
{
    public long Id { get; private set; }
    public int? RuleId { get; set; }
    public string Name { get; set; } = "";
    public AlarmType Type { get; set; }
    public AlarmPriority Priority { get; set; }
    public Guid DeviceId { get; set; }
    public int? VariableId { get; set; }

    /// <summary>Texto da origem no momento do alarme, preservado mesmo que o cadastro mude depois.</summary>
    public string Source { get; set; } = "";
    public string Detail { get; set; } = "";
    public DateTime ActivatedAtUtc { get; set; }
    public DateTime? NormalizedAtUtc { get; set; }
    public DateTime? AcknowledgedAtUtc { get; set; }
    public string? AcknowledgedBy { get; set; }

    public bool IsActive => NormalizedAtUtc is null;
    public bool IsPending => IsActive || AcknowledgedAtUtc is null;

    public AlarmEvent Copy() => (AlarmEvent)MemberwiseClone();
}
