using System.Runtime.CompilerServices;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.History;

namespace CodeControl.Insight.Application.History;

public enum SeriesShape
{
    Line,
    Step,
    Columns
}

public enum PeriodGrouping
{
    QuarterHour,
    Hour,
    Shift,
    Day,
    Month
}

public sealed record HistoryStats
{
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public double? Average { get; init; }

    /// <summary>Total produzido no período, somente para contadores.</summary>
    public double? Total { get; init; }
    public long Records { get; init; }

    /// <summary>Acionamentos, pulsos ou partidas.</summary>
    public long? Events { get; init; }
    public TimeSpan? ActiveTime { get; init; }
    public TimeSpan? InactiveTime { get; init; }
}

public sealed record HistorySeries(Variable Variable, SeriesShape Shape, IReadOnlyList<SeriesPoint> Points, HistoryStats Stats, PeriodGrouping? Grouping = null);

public sealed record HistoryRow(DateTime Utc, DateTime? ReceivedUtc, double? Raw, double? Value, bool? State, DataQuality Quality);

public sealed record PeriodPoint(DateTime LocalStart, string Label, PeriodTotal Total);

public sealed class HistoryService(IHistoryReader reader, ISettingsStore settings, TimeProvider clock)
{
    private const int ChartSlices = 600;

    public async Task<HistorySeries> GetSeriesAsync(Variable variable, DateTime fromUtc, DateTime toUtc, QualityFilter filter = QualityFilter.All, CancellationToken ct = default) =>
        variable.Type switch
        {
            VariableType.Analog => await AnalogSeriesAsync(variable, fromUtc, toUtc, filter, ct),
            VariableType.Discrete => await DiscreteSeriesAsync(variable, fromUtc, toUtc, filter, ct),
            _ => await PeriodSeriesAsync(variable, fromUtc, toUtc, ct)
        };

    private async Task<HistorySeries> AnalogSeriesAsync(Variable variable, DateTime from, DateTime to, QualityFilter filter, CancellationToken ct)
    {
        var decimator = new SeriesDecimator(from, to, ChartSlices);
        var maxGap = MaxGap(variable.Analog!);
        double sum = 0, min = double.MaxValue, max = double.MinValue;
        long usable = 0, records = 0;
        DateTime? previous = null;
        await foreach (var sample in reader.StreamAnalogAsync(variable.Id, from, to, ct))
        {
            if (sample.Quality != DataQuality.Offline && Matches(sample.Quality, filter)) records++;
            if (sample.Value is { } value && sample.Quality.IsUsable())
            {
                usable++;
                sum += value;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }
            // Um intervalo maior que o esperado também quebra a linha, mesmo sem marcador de interrupção.
            if (previous is { } p && maxGap is { } gap && sample.SourceUtc - p > gap) decimator.Add(p.AddMilliseconds(1), null);
            decimator.Add(sample.SourceUtc, Matches(sample.Quality, filter) ? sample.Value : null);
            previous = sample.SourceUtc;
        }

        return new(variable, SeriesShape.Line, decimator.Finish(), new HistoryStats
        {
            Records = records,
            Minimum = usable > 0 ? min : null,
            Maximum = usable > 0 ? max : null,
            Average = usable > 0 ? sum / usable : null
        });
    }

    private async Task<HistorySeries> DiscreteSeriesAsync(Variable variable, DateTime from, DateTime to, QualityFilter filter, CancellationToken ct)
    {
        var points = new List<SeriesPoint>();
        long records = 0, activations = 0;
        TimeSpan active = default, inactive = default;
        var before = await reader.FindDigitalBeforeAsync(variable.Id, from, ct);
        var state = before?.State;
        var since = from;
        if (state is { } initial) points.Add(new(from, initial ? 1 : 0));

        await foreach (var item in reader.StreamDigitalAsync(variable.Id, from, to, ct))
        {
            Accumulate(item.SourceUtc);
            if (item.State == true && state == false) activations++;
            if (item.Quality != DataQuality.Offline && Matches(item.Quality, filter)) records++;
            state = item.State;
            since = item.SourceUtc;
            if (points.Count < 20_000) points.Add(new(item.SourceUtc, item.State is { } s && Matches(item.Quality, filter) ? s ? 1 : 0 : null));
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var end = to < now ? to : now;
        Accumulate(end);
        if (state is { } final && end > since) points.Add(new(end, final ? 1 : 0));
        return new(variable, SeriesShape.Step, points, new HistoryStats { Records = records, Events = activations, ActiveTime = active, InactiveTime = inactive });

        void Accumulate(DateTime until)
        {
            if (until <= since) return;
            if (state == true) active += until - since;
            else if (state == false) inactive += until - since;
        }
    }

    private async Task<HistorySeries> PeriodSeriesAsync(Variable variable, DateTime from, DateTime to, CancellationToken ct)
    {
        var grouping = (to - from).TotalHours switch { <= 6 => PeriodGrouping.QuarterHour, <= 72 => PeriodGrouping.Hour, <= 24 * 120 => PeriodGrouping.Day, _ => PeriodGrouping.Month };
        var periods = await GetPeriodsAsync(variable, from, to, grouping, ct);
        var counter = variable.Type == VariableType.Counter;
        var factor = variable.Digital!.Factor;
        var points = periods.Select(p => new SeriesPoint(
            LocalClock.ToUtc(p.LocalStart, clock.LocalTimeZone),
            counter ? p.Total.Pulses * factor : p.Total.RunSeconds / 3600)).ToList();
        var values = points.Select(p => p.Value!.Value).ToList();
        return new(variable, SeriesShape.Columns, points, new HistoryStats
        {
            Records = periods.Count,
            Minimum = values.Count > 0 ? values.Min() : null,
            Maximum = values.Count > 0 ? values.Max() : null,
            Average = values.Count > 0 ? values.Average() : null,
            Total = counter ? values.Sum() : null,
            Events = counter ? periods.Sum(p => p.Total.Pulses) : periods.Sum(p => p.Total.Starts),
            ActiveTime = counter ? null : TimeSpan.FromSeconds(periods.Sum(p => p.Total.RunSeconds)),
            InactiveTime = counter ? null : TimeSpan.FromSeconds(periods.Sum(p => p.Total.OffSeconds))
        }, grouping);
    }

    /// <summary>Agrupa os blocos de 15 minutos em horas, turnos, dias ou meses do calendário local.</summary>
    public async Task<IReadOnlyList<PeriodPoint>> GetPeriodsAsync(Variable variable, DateTime fromUtc, DateTime toUtc, PeriodGrouping grouping, CancellationToken ct = default)
    {
        var schedule = settings.Get<AcquisitionSettings>().Schedule;
        var totals = await reader.ReadPeriodsAsync([variable.Id], fromUtc, toUtc, ct);
        return [.. totals
            .Select(t => (Key: KeyOf(TimeZoneInfo.ConvertTimeFromUtc(t.BucketUtc, clock.LocalTimeZone)), Total: t))
            .GroupBy(x => x.Key)
            .OrderBy(g => g.Key.Start)
            .Select(g => new PeriodPoint(g.Key.Start, g.Key.Label, new PeriodTotal(variable.Id, g.Min(x => x.Total.BucketUtc))
            {
                Pulses = g.Sum(x => x.Total.Pulses),
                RunSeconds = g.Sum(x => x.Total.RunSeconds),
                OffSeconds = g.Sum(x => x.Total.OffSeconds),
                Starts = g.Sum(x => x.Total.Starts)
            }))];

        (DateTime Start, string Label) KeyOf(DateTime local)
        {
            switch (grouping)
            {
                case PeriodGrouping.QuarterHour: return (local, $"{local:dd/MM HH:mm}");
                case PeriodGrouping.Hour:
                    var hour = local.Date.AddHours(local.Hour);
                    return (hour, $"{hour:dd/MM HH:mm}");
                case PeriodGrouping.Shift:
                    var (shift, start) = schedule.Find(local);
                    return (start, $"{start:dd/MM} · {shift.Name}");
                case PeriodGrouping.Month:
                    var month = new DateTime(local.Year, local.Month, 1);
                    return (month, $"{month:MM/yyyy}");
                default: return (local.Date, $"{local:dd/MM/yyyy}");
            }
        }
    }

    /// <summary>Página de registros, do mais recente para o mais antigo.</summary>
    public async Task<IReadOnlyList<HistoryRow>> GetPageAsync(Variable variable, DateTime fromUtc, DateTime toUtc, QualityFilter filter, int page, int pageSize, CancellationToken ct = default)
    {
        switch (variable.Type)
        {
            case VariableType.Analog:
                var samples = await reader.ReadAnalogPageAsync(variable.Id, fromUtc, toUtc, filter, page * pageSize, pageSize, ct);
                return [.. samples.Select(ToRow)];
            case VariableType.Discrete:
                var events = await reader.ReadDigitalPageAsync(variable.Id, fromUtc, toUtc, filter, page * pageSize, pageSize, ct);
                return [.. events.Select(ToRow)];
            default:
                var totals = await reader.ReadPeriodsAsync([variable.Id], fromUtc, toUtc, ct);
                return [.. totals.OrderByDescending(t => t.BucketUtc).Skip(page * pageSize).Take(pageSize).Select(t => ToRow(variable, t))];
        }
    }

    /// <summary>Todos os registros em ordem cronológica, para exportação.</summary>
    public async IAsyncEnumerable<HistoryRow> StreamRowsAsync(Variable variable, DateTime fromUtc, DateTime toUtc, QualityFilter filter, [EnumeratorCancellation] CancellationToken ct = default)
    {
        switch (variable.Type)
        {
            case VariableType.Analog:
                await foreach (var s in reader.StreamAnalogAsync(variable.Id, fromUtc, toUtc, ct))
                    if (Matches(s.Quality, filter)) yield return ToRow(s);
                break;
            case VariableType.Discrete:
                await foreach (var e in reader.StreamDigitalAsync(variable.Id, fromUtc, toUtc, ct))
                    if (Matches(e.Quality, filter)) yield return ToRow(e);
                break;
            default:
                foreach (var t in await reader.ReadPeriodsAsync([variable.Id], fromUtc, toUtc, ct)) yield return ToRow(variable, t);
                break;
        }
    }

    private static HistoryRow ToRow(AnalogSample s) => new(s.SourceUtc, s.ReceivedUtc, s.Raw, s.Value, null, s.Quality);
    private static HistoryRow ToRow(DigitalEvent e) => new(e.SourceUtc, e.ReceivedUtc, null, null, e.State, e.Quality);

    private static HistoryRow ToRow(Variable variable, PeriodTotal t) => variable.Type == VariableType.Counter
        ? new(t.BucketUtc, null, t.Pulses, t.Pulses * variable.Digital!.Factor, null, DataQuality.Good)
        : new(t.BucketUtc, null, t.RunSeconds, t.RunSeconds / 3600, null, DataQuality.Good);

    private static TimeSpan? MaxGap(AnalogSettings s) =>
        s.StorageMode == StorageMode.Interval ? TimeSpan.FromSeconds(s.IntervalSeconds * 3 + 60) : null;

    public static bool Matches(DataQuality quality, QualityFilter filter) => filter switch
    {
        QualityFilter.GoodOnly => quality == DataQuality.Good,
        QualityFilter.ProblemsOnly => quality != DataQuality.Good,
        _ => true
    };
}
