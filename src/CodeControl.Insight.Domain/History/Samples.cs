namespace CodeControl.Insight.Domain.History;

/// <summary>Leitura analógica gravada. <c>Value</c> nulo marca uma interrupção: o gráfico quebra a linha, não interpola.</summary>
public sealed record AnalogSample(int VariableId, DateTime SourceUtc, DateTime ReceivedUtc, double? Raw, double? Value, DataQuality Quality);

public sealed record DigitalEvent(int VariableId, DateTime SourceUtc, DateTime ReceivedUtc, bool? State, DataQuality Quality);

/// <summary>Total de um bloco de 15 minutos. Sempre representa o valor completo do bloco até o momento.</summary>
public sealed record PeriodTotal(int VariableId, DateTime BucketUtc)
{
    public long Pulses { get; init; }
    public double RunSeconds { get; init; }
    public double OffSeconds { get; init; }
    public long Starts { get; init; }
}
