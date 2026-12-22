using System.Text.RegularExpressions;

namespace CodeControl.Insight.Domain.Devices;

public enum DigitalMode
{
    Discrete,
    Counter,
    HourMeter
}

public enum CountEdge
{
    Rising,
    Falling,
    Both
}

/// <summary>Configuração imutável de uma entrada digital. Só os campos do modo atual têm efeito.</summary>
public sealed partial record DigitalSettings
{
    public DigitalMode Mode { get; init; } = DigitalMode.Discrete;

    // Discreta (os textos também são usados pelo horímetro para mostrar o estado atual)
    public string ActiveText { get; init; } = "Ligado";
    public string InactiveText { get; init; } = "Desligado";
    public string ActiveColor { get; init; } = "#0F766E";
    public string InactiveColor { get; init; } = "#64748B";
    public bool Invert { get; init; }
    public bool HistoryEnabled { get; init; } = true;

    // Contador
    public CountEdge Edge { get; init; } = CountEdge.Rising;
    public double Factor { get; init; } = 1;
    public string Unit { get; init; } = "un";
    public double? DailyGoal { get; init; }
    public double InitialValue { get; init; }

    // Horímetro
    public double? MaintenanceHours { get; init; }

    public IEnumerable<FieldError> Validate()
    {
        if (Mode != DigitalMode.Counter)
        {
            if (string.IsNullOrWhiteSpace(ActiveText) || ActiveText.Length > 30)
                yield return new(nameof(ActiveText), "Informe um texto de até 30 caracteres para o estado ativo.");
            if (string.IsNullOrWhiteSpace(InactiveText) || InactiveText.Length > 30)
                yield return new(nameof(InactiveText), "Informe um texto de até 30 caracteres para o estado inativo.");
            if (!ColorPattern().IsMatch(ActiveColor)) yield return new(nameof(ActiveColor), "Escolha uma cor válida.");
            if (!ColorPattern().IsMatch(InactiveColor)) yield return new(nameof(InactiveColor), "Escolha uma cor válida.");
        }

        if (Mode == DigitalMode.Counter)
        {
            if (!double.IsFinite(Factor) || Factor <= 0) yield return new(nameof(Factor), "O fator precisa ser maior que zero.");
            if (Unit.Length > 16) yield return new(nameof(Unit), "Use no máximo 16 caracteres na unidade.");
            if (DailyGoal is { } goal && !(goal > 0)) yield return new(nameof(DailyGoal), "A meta precisa ser maior que zero.");
            if (!double.IsFinite(InitialValue) || InitialValue < 0) yield return new(nameof(InitialValue), "O valor inicial não pode ser negativo.");
        }

        if (Mode == DigitalMode.HourMeter && MaintenanceHours is { } hours && !(hours > 0))
            yield return new(nameof(MaintenanceHours), "O intervalo de manutenção precisa ser maior que zero.");
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex ColorPattern();
}
