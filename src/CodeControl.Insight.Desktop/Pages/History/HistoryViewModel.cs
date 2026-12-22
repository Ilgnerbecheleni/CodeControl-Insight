using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.History;
using CodeControl.Insight.Desktop.Controls;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Desktop.Pages.Panels;
using CodeControl.Insight.Desktop.Theme;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Devices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages;

public sealed partial class SourceItem(ReportSource source, Action changed) : ObservableObject
{
    public ReportSource Source { get; } = source;
    public int Id => Source.Variable.Id;
    public string Name => Source.Variable.Name;
    public string Detail => $"{Source.Device.Name} · {Source.Variable.Channel}";
    [ObservableProperty] public partial bool IsChecked { get; set; }
    [ObservableProperty] public partial bool IsVisible { get; set; } = true;
    partial void OnIsCheckedChanged(bool value) => changed();
}

public sealed record StatsLine(string Name, string Color, IReadOnlyList<Fact> Facts);

public sealed record HistoryLine(string Time, string Value, string Raw, string Quality, string Received);

/// <summary>Período escolhido: uma janela até agora ou um intervalo de datas.</summary>
public enum HistoryRange
{
    Hour,
    Shift,
    Day,
    Week,
    Month,
    Custom
}

public sealed partial class HistoryViewModel(IShell shell, DeviceCatalog catalog, HistoryService history, ReportService reports, IDesktop desktop) : PageViewModel(shell)
{
    private const int MaxVariables = 8;
    private const int PageSize = 100;
    private CancellationTokenSource? _loading;
    private bool _updating;
    private DateTime _fromUtc, _toUtc;

    public override string Title => "Histórico";
    public override string Subtitle => "Compare variáveis, consulte registros e gere relatórios";

    public IReadOnlyList<Option<HistoryRange>> Ranges { get; } =
    [
        new(HistoryRange.Hour, "Última hora"), new(HistoryRange.Shift, "Últimas 8 horas"), new(HistoryRange.Day, "Últimas 24 horas"),
        new(HistoryRange.Week, "Últimos 7 dias"), new(HistoryRange.Month, "Últimos 30 dias"), new(HistoryRange.Custom, "Escolher datas")
    ];

    public IReadOnlyList<Option<QualityFilter>> Qualities { get; } =
        [new(QualityFilter.All, "Todas as leituras"), new(QualityFilter.GoodOnly, "Somente leituras boas"), new(QualityFilter.ProblemsOnly, "Somente com problema")];

    public IReadOnlyList<Option<PeriodGrouping?>> Groupings { get; } =
        [new(null, "Agrupamento automático"), new(PeriodGrouping.Hour, "Por hora"), new(PeriodGrouping.Shift, "Por turno"), new(PeriodGrouping.Day, "Por dia"), new(PeriodGrouping.Month, "Por mês")];

    [ObservableProperty] public partial IReadOnlyList<SourceItem> Sources { get; private set; } = [];
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial HistoryRange Range { get; set; } = HistoryRange.Day;
    [ObservableProperty] public partial DateTime? FromDate { get; set; } = DateTime.Today;
    [ObservableProperty] public partial DateTime? ToDate { get; set; } = DateTime.Today;
    [ObservableProperty] public partial string FromTime { get; set; } = "00:00";
    [ObservableProperty] public partial string ToTime { get; set; } = "23:59";
    [ObservableProperty] public partial QualityFilter Quality { get; set; }
    [ObservableProperty] public partial PeriodGrouping? Grouping { get; set; }

    [ObservableProperty] public partial bool IsLoading { get; private set; }
    [ObservableProperty] public partial bool HasSelection { get; private set; }
    [ObservableProperty] public partial ChartModel? Trend { get; private set; }
    [ObservableProperty] public partial ChartModel? Periods { get; private set; }
    [ObservableProperty] public partial bool HasTrend { get; private set; }
    [ObservableProperty] public partial bool HasPeriods { get; private set; }
    [ObservableProperty] public partial bool IsEmpty { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<StatsLine> Stats { get; private set; } = [];

    [ObservableProperty] public partial IReadOnlyList<SourceItem> Selected { get; private set; } = [];
    [ObservableProperty] public partial SourceItem? TableSource { get; set; }
    [ObservableProperty] public partial IReadOnlyList<HistoryLine> Rows { get; private set; } = [];
    [ObservableProperty] public partial int PageIndex { get; private set; }
    [ObservableProperty] public partial bool HasNextPage { get; private set; }

    public string PageText => $"Página {PageIndex + 1}";
    public bool HasPreviousPage => PageIndex > 0;

    partial void OnSearchChanged(string value)
    {
        foreach (var item in Sources) item.IsVisible = item.IsChecked || $"{item.Name} {item.Detail} {item.Source.Device.Location}".Contains(value.Trim(), StringComparison.CurrentCultureIgnoreCase);
    }

    partial void OnRangeChanged(HistoryRange value)
    {
        if (value != HistoryRange.Custom) _ = LoadAsync();
    }

    partial void OnQualityChanged(QualityFilter value) => _ = LoadAsync();
    partial void OnGroupingChanged(PeriodGrouping? value) => _ = LoadAsync();

    partial void OnPageIndexChanged(int value)
    {
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(HasPreviousPage));
    }

    partial void OnTableSourceChanged(SourceItem? value)
    {
        if (!_updating) _ = LoadPageAsync(0);
    }

    public override Task EnterAsync(object? argument)
    {
        catalog.Changed -= Reload;
        catalog.Changed += Reload;
        if (argument is int id)
        {
            _updating = true;
            Reload();
            foreach (var item in Sources) item.IsChecked = item.Id == id;
            _updating = false;
        }
        else
        {
            Reload();
        }
        return LoadAsync();
    }

    public override void Leave()
    {
        catalog.Changed -= Reload;
        _loading?.Cancel();
    }

    private void Reload()
    {
        var selected = Sources.Where(s => s.IsChecked).Select(s => s.Id).ToHashSet();
        var previous = _updating;
        _updating = true;
        Sources = [.. catalog.Variables.Where(s => s.Variable.IsEnabled)
            .OrderBy(s => s.Device.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Variable.Channel, StringComparer.Ordinal)
            .Select(s => new SourceItem(s, OnSelectionChanged) { IsChecked = selected.Contains(s.Variable.Id) })];
        OnSearchChanged(Search);
        _updating = previous;
    }

    private void OnSelectionChanged()
    {
        if (_updating) return;
        if (Sources.Count(s => s.IsChecked) > MaxVariables)
        {
            _updating = true;
            Sources.Except(Selected).First(s => s.IsChecked).IsChecked = false;
            _updating = false;
            Shell.Toast($"Compare até {MaxVariables} variáveis por vez.", ToastKind.Info);
            return;
        }
        _ = LoadAsync();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        _updating = true;
        foreach (var item in Sources) item.IsChecked = false;
        _updating = false;
        _ = LoadAsync();
    }

    private (DateTime From, DateTime To) ReadRange()
    {
        var now = DateTime.UtcNow;
        if (Range != HistoryRange.Custom)
            return (now - Range switch
            {
                HistoryRange.Hour => TimeSpan.FromHours(1),
                HistoryRange.Shift => TimeSpan.FromHours(8),
                HistoryRange.Day => TimeSpan.FromHours(24),
                HistoryRange.Week => TimeSpan.FromDays(7),
                _ => TimeSpan.FromDays(30)
            }, now);

        var errors = new List<FieldError>();
        var from = Read("From", FromDate, FromTime);
        var to = Read("To", ToDate, ToTime);
        if (errors.Count == 0 && from >= to) errors.Add(new("To", "O fim deve ser depois do início."));
        if (errors.Count > 0) throw new ValidationException(errors);
        return (from.ToUniversalTime(), to.ToUniversalTime());

        DateTime Read(string field, DateTime? date, string time)
        {
            if (date is { } day && TimeOnly.TryParseExact(time.Trim(), ["H:mm", "HH:mm"], out var clock)) return DateTime.SpecifyKind(day.Date + clock.ToTimeSpan(), DateTimeKind.Local);
            errors.Add(new(field, "Informe data e hora, como 14:30."));
            return default;
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        // Uma nova escolha cancela a consulta anterior: só o último pedido chega à tela.
        _loading?.Cancel();
        var cancel = _loading = new CancellationTokenSource();
        var ct = cancel.Token;
        Errors.Clear();
        try
        {
            (_fromUtc, _toUtc) = ReadRange();
            var chosen = Sources.Where(s => s.IsChecked).ToList();
            // Mantém a ordem de escolha para que a cor de cada variável não mude ao acrescentar outra.
            Selected = [.. Selected.Select(p => chosen.FirstOrDefault(c => c.Id == p.Id)).OfType<SourceItem>(), .. chosen.Where(c => Selected.All(p => p.Id != c.Id))];
            HasSelection = Selected.Count > 0;
            _updating = true;
            TableSource = Selected.FirstOrDefault(s => s.Id == TableSource?.Id) ?? Selected.FirstOrDefault();
            _updating = false;
            if (!HasSelection)
            {
                (HasTrend, HasPeriods, IsEmpty, Stats, Rows) = (false, false, false, [], []);
                return;
            }

            IsLoading = true;
            var (selected, from, to, quality, grouping) = (Selected, _fromUtc, _toUtc, Quality, Grouping);
            var loaded = await Task.Run(() => QueryAsync(selected, from, to, quality, grouping, ct), ct);
            ct.ThrowIfCancellationRequested();

            var lines = loaded.Where(l => l.Series.Shape != SeriesShape.Columns).ToList();
            var columns = loaded.Where(l => l.Series.Shape == SeriesShape.Columns).ToList();
            Trend = lines.Count > 0 ? ChartFactory.Trend([.. lines.Select(l => new ChartLine(Label(l.Item), l.Color, l.Series))], from, to) : null;
            Periods = columns.Count > 0 ? ChartFactory.Columns([.. columns.Select(l => (Label(l.Item), l.Color, l.Item.Source.Variable, l.Periods))]) : null;
            HasTrend = lines.Any(l => l.Series.Points.Any(p => p.Value is not null));
            HasPeriods = columns.Any(l => l.Periods.Count > 0);
            IsEmpty = !HasTrend && !HasPeriods;
            Stats = [.. loaded.Select(l => new StatsLine(Label(l.Item), l.Color, [.. Describe(l.Item.Source.Variable, l.Series.Stats)]))];
            await LoadPageAsync(0);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ValidationException ex)
        {
            Errors.Set(ex.Errors);
        }
        catch (Exception ex)
        {
            if (ex is DomainException) Shell.Toast(ex.Message, ToastKind.Error);
            else Shell.Report(ex);
        }
        finally
        {
            if (ReferenceEquals(_loading, cancel)) IsLoading = false;
        }
    }

    private sealed record Loaded(SourceItem Item, string Color, HistorySeries Series, IReadOnlyList<PeriodPoint> Periods);

    private async Task<List<Loaded>> QueryAsync(IReadOnlyList<SourceItem> items, DateTime from, DateTime to, QualityFilter quality, PeriodGrouping? grouping, CancellationToken ct)
    {
        var result = new List<Loaded>();
        for (var i = 0; i < items.Count; i++)
        {
            var variable = items[i].Source.Variable;
            var series = await history.GetSeriesAsync(variable, from, to, quality, ct);
            IReadOnlyList<PeriodPoint> periods = series.Shape == SeriesShape.Columns
                ? await history.GetPeriodsAsync(variable, from, to, grouping ?? series.Grouping ?? PeriodGrouping.Hour, ct)
                : [];
            result.Add(new(items[i], ChartTheme.SeriesColors[i % ChartTheme.SeriesColors.Count], series, periods));
        }
        return result;
    }

    private string Label(SourceItem item) => Selected.Select(s => s.Source.Device.Id).Distinct().Count() > 1 ? item.Source.Label : item.Name;

    private static IEnumerable<Fact> Describe(Variable variable, HistoryStats stats)
    {
        switch (variable.Type)
        {
            case VariableType.Analog:
                yield return new("Mínimo", Present.Quantity(stats.Minimum, variable));
                yield return new("Média", Present.Quantity(stats.Average, variable));
                yield return new("Máximo", Present.Quantity(stats.Maximum, variable));
                yield return new("Registros", stats.Records.ToString("N0"));
                break;
            case VariableType.Counter:
                yield return new("Total no período", Present.Quantity(stats.Total, variable));
                yield return new("Pulsos", stats.Events?.ToString("N0") ?? Present.NoValue);
                break;
            default:
                var name = variable.Type == VariableType.HourMeter ? "Partidas" : "Acionamentos";
                yield return new($"Tempo {variable.Digital!.ActiveText.ToLower()}", Present.Hours(stats.ActiveTime));
                yield return new($"Tempo {variable.Digital!.InactiveText.ToLower()}", Present.Hours(stats.InactiveTime));
                yield return new(name, stats.Events?.ToString("N0") ?? Present.NoValue);
                if (stats is { ActiveTime: { } on, InactiveTime: { } off } && (on + off).TotalSeconds > 0)
                    yield return new("Tempo ativo", $"{on / (on + off):P1}");
                break;
        }
    }

    [RelayCommand]
    private Task NextPageAsync() => LoadPageAsync(PageIndex + 1);

    [RelayCommand]
    private Task PreviousPageAsync() => LoadPageAsync(PageIndex - 1);

    private async Task LoadPageAsync(int page)
    {
        if (TableSource is not { } source) return;
        var variable = source.Source.Variable;
        try
        {
            var (from, to, quality) = (_fromUtc, _toUtc, Quality);
            // Página cheia indica que pode haver outra, sem precisar contar a tabela inteira.
            var rows = await Task.Run(() => history.GetPageAsync(variable, from, to, quality, page, PageSize));
            HasNextPage = rows.Count == PageSize;
            PageIndex = page;
            Rows = [.. rows.Select(r => new HistoryLine(
                Present.DateTimeText(r.Utc),
                r.State is { } state ? Present.State(state, variable) : variable.Type == VariableType.HourMeter ? Present.Hours(TimeSpan.FromHours(r.Value ?? 0)) : Present.Quantity(r.Value, variable),
                r.Raw is { } raw ? variable.Type == VariableType.Analog ? $"{Present.Number(raw, 3)} mA" : Present.Number(raw, 0) : "",
                Present.Quality(r.Quality), r.ReceivedUtc is null ? "" : Present.DateTimeText(r.ReceivedUtc)))];
        }
        catch (Exception ex)
        {
            Shell.Report(ex);
        }
    }

    [RelayCommand]
    private void Export() => Shell.OpenPanel(new ExportPanel(Shell, reports, desktop, [.. Selected.Select(s => s.Source)], _fromUtc, _toUtc, Quality,
        () => (HasTrend ? Trend : Periods) is { } chart ? HistoryChart.ToPng(chart) : null));
}
