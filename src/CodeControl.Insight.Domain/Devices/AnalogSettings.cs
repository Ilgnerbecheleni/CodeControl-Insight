namespace CodeControl.Insight.Domain.Devices;

public enum StorageMode
{
    Interval,
    OnChange,
    Deadband
}

/// <summary>
/// Configuração imutável de uma entrada analógica. Por ser um record, uma edição sempre gera
/// um novo objeto: a aquisição nunca enxerga uma configuração alterada pela metade.
/// </summary>
public sealed record AnalogSettings
{
    /// <summary>Folga em torno da faixa de entrada antes de sinalizar defeito (2,5% do span: 3,6 a 20,4 mA).</summary>
    private const double RangeTolerance = 0.025;

    public string Quantity { get; init; } = "Corrente";
    public string Unit { get; init; } = "mA";
    public double InputMin { get; init; } = 4;
    public double InputMax { get; init; } = 20;
    public double ScaleMin { get; init; } = 4;
    public double ScaleMax { get; init; } = 20;
    public int Decimals { get; init; } = 2;
    public bool HistoryEnabled { get; init; } = true;
    public StorageMode StorageMode { get; init; } = StorageMode.Interval;
    public int IntervalSeconds { get; init; } = 10;
    public double Deadband { get; init; } = 0.5;
    public double? LowLimit { get; init; }
    public double? HighLimit { get; init; }

    /// <summary>Conversão linear de corrente para unidade de engenharia, sem limitar o resultado à escala.</summary>
    public double Convert(double milliamps) =>
        ScaleMin + (milliamps - InputMin) * (ScaleMax - ScaleMin) / (InputMax - InputMin);

    public DataQuality Classify(double milliamps)
    {
        if (!double.IsFinite(milliamps)) return DataQuality.Invalid;
        var tolerance = (InputMax - InputMin) * RangeTolerance;
        if (milliamps < InputMin - tolerance - 1e-9) return DataQuality.UnderRange;
        if (milliamps > InputMax + tolerance + 1e-9) return DataQuality.OverRange;
        return DataQuality.Good;
    }

    public IEnumerable<FieldError> Validate()
    {
        if (string.IsNullOrWhiteSpace(Quantity)) yield return new(nameof(Quantity), "Escolha a grandeza medida.");
        if (Unit.Length > 16) yield return new(nameof(Unit), "Use no máximo 16 caracteres na unidade.");
        if (!double.IsFinite(InputMin) || !double.IsFinite(InputMax) || InputMin < 0 || InputMax > 24 || InputMax - InputMin < 1)
            yield return new(nameof(InputMax), "A faixa de entrada deve ficar entre 0 e 24 mA, com diferença mínima de 1 mA.");
        if (!double.IsFinite(ScaleMin) || !double.IsFinite(ScaleMax) || ScaleMin == ScaleMax)
            yield return new(nameof(ScaleMax), "O início e o fim da escala precisam ser diferentes.");
        if (Decimals is < 0 or > 6) yield return new(nameof(Decimals), "Use de 0 a 6 casas decimais.");
        if (IntervalSeconds is < 1 or > 86400) yield return new(nameof(IntervalSeconds), "O intervalo deve ficar entre 1 segundo e 24 horas.");
        if (StorageMode == StorageMode.Deadband && !(Deadband > 0)) yield return new(nameof(Deadband), "Informe uma variação mínima maior que zero.");
        if (LowLimit is { } low && HighLimit is { } high && low >= high)
            yield return new(nameof(HighLimit), "O limite superior deve ser maior que o inferior.");
    }
}

/// <summary>Grandezas predefinidas e unidades sugeridas. A unidade continua sendo de digitação livre.</summary>
public static class QuantityCatalog
{
    public const string Custom = "Personalizada";

    public static readonly IReadOnlyDictionary<string, string[]> Units = new Dictionary<string, string[]>
    {
        ["Temperatura"] = ["°C", "°F", "K"],
        ["Pressão"] = ["bar", "kPa", "MPa", "psi", "mca"],
        ["Nível"] = ["%", "L", "m", "cm", "mm", "m³"],
        ["Vazão"] = ["m³/h", "L/min", "L/s", "L/h"],
        ["Corrente"] = ["mA", "A"],
        ["Tensão"] = ["V", "mV", "kV"],
        ["Umidade"] = ["%UR", "%"],
        ["Peso"] = ["kg", "g", "t"],
        ["Volume"] = ["L", "m³", "mL"],
        ["Velocidade"] = ["rpm", "m/s", "m/min", "km/h"],
        [Custom] = []
    };
}
