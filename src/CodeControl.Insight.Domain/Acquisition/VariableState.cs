using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Domain.Acquisition;

/// <summary>
/// Acumuladores persistidos de uma variável digital. A referência do firmware (<see cref="LastPulses"/>)
/// e os totais são gravados na mesma transação: se o computador desligar no meio, os dois voltam juntos
/// ao último ponto gravado e a próxima mensagem recompõe a diferença.
/// </summary>
public sealed class VariableState
{
    public int VariableId { get; init; }
    public DigitalMode Mode { get; set; }

    public string? BootId { get; set; }
    public long? LastPulses { get; set; }
    public long? LastRuntimeSeconds { get; set; }
    public DateTime? LastMessageUtc { get; set; }

    public bool? State { get; set; }
    public DateTime? StateSinceUtc { get; set; }

    // Contador
    public long Pulses { get; set; }
    public long Events { get; set; }
    public DateTime? FirstEventUtc { get; set; }
    public DateTime? LastEventUtc { get; set; }
    public DateTime? ResetAtUtc { get; set; }

    // Horímetro
    public double RunSeconds { get; set; }
    public double OffSeconds { get; set; }
    public long Starts { get; set; }
    public double? LastOperationSeconds { get; set; }
    public double CurrentOperationSeconds { get; set; }
    public double MaintenanceBaseSeconds { get; set; }

    public VariableState Clone() => (VariableState)MemberwiseClone();

    /// <summary>Zera somente os contadores lógicos. A referência do firmware é mantida.</summary>
    public void ResetCounter(DateTime nowUtc)
    {
        Pulses = 0;
        Events = 0;
        FirstEventUtc = null;
        LastEventUtc = null;
        ResetAtUtc = nowUtc;
    }

    public void RegisterMaintenance() => MaintenanceBaseSeconds = RunSeconds;
}
