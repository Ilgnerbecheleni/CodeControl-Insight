namespace CodeControl.Insight.Domain.Acquisition;

public sealed record Shift(string Name, TimeOnly Start);

/// <summary>Turnos de trabalho. Cada turno termina quando o próximo começa.</summary>
public sealed record ShiftSchedule(IReadOnlyList<Shift> Shifts)
{
    public static readonly ShiftSchedule Default = new(
        [new("1º turno", new(6, 0)), new("2º turno", new(14, 0)), new("3º turno", new(22, 0))]);

    public IEnumerable<FieldError> Validate()
    {
        if (Shifts.Count == 0) yield return new(nameof(Shifts), "Cadastre pelo menos um turno.");
        if (Shifts.Any(s => string.IsNullOrWhiteSpace(s.Name))) yield return new(nameof(Shifts), "Todos os turnos precisam de nome.");
        if (Shifts.Any(s => s.Start.Minute % PeriodBucket.Minutes != 0 || s.Start.Second != 0))
            yield return new(nameof(Shifts), $"O início do turno deve ser múltiplo de {PeriodBucket.Minutes} minutos.");
        if (Shifts.Select(s => s.Start).Distinct().Count() != Shifts.Count)
            yield return new(nameof(Shifts), "Dois turnos não podem começar no mesmo horário.");
    }

    public (Shift Shift, DateTime StartLocal) Find(DateTime local)
    {
        var ordered = Shifts.OrderBy(s => s.Start).ToList();
        var time = TimeOnly.FromDateTime(local);
        var current = ordered.LastOrDefault(s => s.Start <= time);
        return current is not null
            ? (current, local.Date + current.Start.ToTimeSpan())
            : (ordered[^1], local.Date.AddDays(-1) + ordered[^1].Start.ToTimeSpan());
    }
}

/// <summary>Os totais de produção e funcionamento são gravados em blocos fixos de 15 minutos.</summary>
public static class PeriodBucket
{
    public const int Minutes = 15;

    public static DateTime StartOf(DateTime utc) =>
        new(utc.Ticks - utc.Ticks % TimeSpan.FromMinutes(Minutes).Ticks, DateTimeKind.Utc);
}
