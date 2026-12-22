using CodeControl.Insight.Application.History;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain.Devices;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Kernel.Sketches;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;

namespace CodeControl.Insight.Desktop.Theme;

public sealed record ChartModel(IReadOnlyList<ISeries> Series, IReadOnlyList<ICartesianAxis> XAxes, IReadOnlyList<ICartesianAxis> YAxes);

public sealed record ChartLine(string Name, string Color, HistorySeries History, int? Decimals = null);

/// <summary>Converte séries do histórico em gráficos. Interrupções viram falhas na linha, nunca interpolação.</summary>
public static class ChartFactory
{
    /// <summary>Analógicas em linhas, com um eixo por unidade, e estados digitais em degraus.</summary>
    public static ChartModel Trend(IReadOnlyList<ChartLine> lines, DateTime fromUtc, DateTime toUtc, double? min = null, double? max = null)
    {
        var series = new List<ISeries>();
        var axes = new List<ICartesianAxis>();
        var units = new Dictionary<string, int>();
        foreach (var line in lines)
        {
            var variable = line.History.Variable;
            var isState = line.History.Shape == SeriesShape.Step;
            var key = isState ? "\0estado" : variable.Unit;
            if (!units.TryGetValue(key, out var axis))
            {
                axis = units[key] = axes.Count;
                axes.Add(isState ? StateAxis(lines.Count(l => l.History.Shape == SeriesShape.Step) == 1 ? variable : null) : ValueAxis(variable.Unit, axes.Count > 0, min, max));
            }
            var points = line.History.Points.Select(p => new DateTimePoint(p.Utc.ToLocalTime(), p.Value)).ToList();
            var decimals = line.Decimals ?? Present.Decimals(variable);
            series.Add(isState
                ? new StepLineSeries<DateTimePoint>
                {
                    Name = line.Name, Values = points, ScalesYAt = axis, GeometrySize = 0, GeometryFill = null, GeometryStroke = null,
                    Stroke = new SolidColorPaint(ChartTheme.Color(line.Color), 2), Fill = new SolidColorPaint(ChartTheme.Color(line.Color, 28)),
                    YToolTipLabelFormatter = p => p.Model?.Value is { } v ? Present.State(v > 0.5, variable) : Present.NoValue
                }
                : new LineSeries<DateTimePoint>
                {
                    Name = line.Name, Values = points, ScalesYAt = axis, LineSmoothness = 0, GeometrySize = 0, GeometryFill = null, GeometryStroke = null,
                    Stroke = new SolidColorPaint(ChartTheme.Color(line.Color), 2), Fill = null,
                    YToolTipLabelFormatter = p => p.Model?.Value is { } v ? $"{Present.Number(v, decimals)} {variable.Unit}" : Present.NoValue
                });
        }
        return new ChartModel(series, [TimeAxis(fromUtc, toUtc)], axes.Count > 0 ? axes : [ValueAxis("", false, null, null)]);
    }

    /// <summary>Produção ou funcionamento por hora, dia ou mês.</summary>
    public static ChartModel Columns(IReadOnlyList<(string Name, string Color, Variable Variable, IReadOnlyList<PeriodPoint> Points)> items)
    {
        var labels = items.SelectMany(i => i.Points).OrderBy(p => p.LocalStart).Select(p => (p.LocalStart, p.Label)).DistinctBy(p => p.LocalStart).ToList();
        var axes = new List<ICartesianAxis>();
        var units = new Dictionary<string, int>();
        var series = new List<ISeries>();
        foreach (var (name, color, variable, points) in items)
        {
            if (!units.TryGetValue(variable.Unit, out var axis))
            {
                axis = units[variable.Unit] = axes.Count;
                axes.Add(ValueAxis(variable.Unit, axes.Count > 0, 0, null));
            }
            var byStart = points.ToDictionary(p => p.LocalStart, p => PeriodValue(variable, p));
            series.Add(new ColumnSeries<double>
            {
                Name = name, Values = [.. labels.Select(l => byStart.GetValueOrDefault(l.LocalStart))], ScalesYAt = axis,
                Fill = new SolidColorPaint(ChartTheme.Color(color)), Stroke = null, Rx = 3, Ry = 3, MaxBarWidth = 34, Padding = 3,
                YToolTipLabelFormatter = p => Present.Quantity(p.Model, variable)
            });
        }
        return new ChartModel(series,
            [new Axis { Labels = [.. labels.Select(l => l.Label)], LabelsPaint = ChartTheme.Text, TextSize = 12, SeparatorsPaint = null, MinStep = 1 }],
            axes.Count > 0 ? axes : [ValueAxis("", false, 0, null)]);
    }

    /// <summary>Quantidade produzida ou horas ligadas em um período.</summary>
    public static double PeriodValue(Variable variable, PeriodPoint point) =>
        variable.Type == VariableType.Counter ? point.Total.Pulses * variable.Digital!.Factor : point.Total.RunSeconds / 3600;

    private static DateTimeAxis TimeAxis(DateTime fromUtc, DateTime toUtc)
    {
        var span = toUtc - fromUtc;
        var format = span.TotalMinutes <= 10 ? "HH:mm:ss" : span.TotalHours <= 26 ? "HH:mm" : span.TotalDays <= 8 ? "dd/MM HH:mm" : "dd/MM/yy";
        return new DateTimeAxis(TimeSpan.FromSeconds(1), date => date.ToString(format))
        {
            MinLimit = fromUtc.ToLocalTime().Ticks, MaxLimit = toUtc.ToLocalTime().Ticks,
            LabelsPaint = ChartTheme.Text, TextSize = 12, SeparatorsPaint = null, MinStep = span.Ticks / 8d
        };
    }

    private static Axis ValueAxis(string unit, bool atEnd, double? min, double? max) => new()
    {
        Name = unit.Length > 0 ? unit : null, NameTextSize = 12, NamePaint = ChartTheme.Text, LabelsPaint = ChartTheme.Text, TextSize = 12,
        SeparatorsPaint = atEnd ? null : ChartTheme.Grid, MinLimit = min, MaxLimit = max,
        Position = atEnd ? LiveChartsCore.Measure.AxisPosition.End : LiveChartsCore.Measure.AxisPosition.Start,
        Labeler = v => v.ToString("#,0.##")
    };

    // Com um único estado, o eixo mostra os textos dele. Com vários, cada um tem os seus e só a dica os mostra.
    private static Axis StateAxis(Variable? only) => new()
    {
        MinLimit = -0.05, MaxLimit = 1.25, IsVisible = only is not null, MinStep = 1, ForceStepToMin = true, SeparatorsPaint = null,
        LabelsPaint = ChartTheme.Text, TextSize = 12, Labeler = v => only is not null && v is 0 or 1 ? Present.State(v > 0.5, only!) : ""
    };
}
