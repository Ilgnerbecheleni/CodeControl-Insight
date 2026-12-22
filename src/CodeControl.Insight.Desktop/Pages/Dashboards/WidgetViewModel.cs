using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.History;
using CodeControl.Insight.Dashboards;
using CodeControl.Insight.Desktop.Controls;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Desktop.Pages.Panels;
using CodeControl.Insight.Desktop.Theme;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Devices;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CodeControl.Insight.Desktop.Pages;

public sealed record BarLine(string Name, string Value, double Fraction);

/// <summary>Um componente na tela. Conserva a instância entre edições para não piscar nem recarregar gráficos à toa.</summary>
public sealed partial class WidgetViewModel : ObservableObject
{
    private readonly DeviceCatalog _catalog;
    private readonly ILiveData _live;
    private readonly HistoryService _history;
    private DateTime _nextHistory;
    private bool _loading;

    public WidgetViewModel(Widget widget, DeviceCatalog catalog, ILiveData live, HistoryService history)
    {
        (_catalog, _live, _history, Widget) = (catalog, live, history, widget);
        Bind();
    }

    public Widget Widget { get; private set; }
    public Guid Id => Widget.Id;
    public WidgetDefinition Definition => WidgetCatalog.Get(Widget.Type);
    public WidgetOptions Options => Widget.Options;
    public string TemplateKey => $"Widget.{Widget.Type}";
    public IReadOnlyList<VariableItem> Items { get; private set; } = [];
    public VariableItem? Item => Items.Count > 0 ? Items[0] : null;
    public string Color => ChartTheme.Readable(Options.Color);
    public string Text => Options.Text.Length > 0 ? Options.Text : "Escreva um texto nas propriedades";

    [ObservableProperty] public partial int X { get; private set; }
    [ObservableProperty] public partial int Y { get; private set; }
    [ObservableProperty] public partial int Width { get; private set; }
    [ObservableProperty] public partial int Height { get; private set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }

    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty] public partial string ValueText { get; private set; } = Present.NoValue;
    [ObservableProperty] public partial string UnitText { get; private set; } = "";
    [ObservableProperty] public partial string Note { get; private set; } = "";
    [ObservableProperty] public partial string StatusText { get; private set; } = "";
    [ObservableProperty] public partial StatusKind Status { get; private set; }
    [ObservableProperty] public partial bool ShowStatus { get; private set; }
    [ObservableProperty] public partial string? Message { get; private set; }
    [ObservableProperty] public partial double? Value { get; private set; }
    [ObservableProperty] public partial double Minimum { get; private set; }
    [ObservableProperty] public partial double Maximum { get; private set; } = 100;
    [ObservableProperty] public partial string MinimumText { get; private set; } = "";
    [ObservableProperty] public partial string MaximumText { get; private set; } = "";
    [ObservableProperty] public partial string ValueColor { get; private set; } = "";
    [ObservableProperty] public partial double Progress { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<Fact> Facts { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<BarLine> Bars { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<AlarmLine> Alarms { get; private set; } = [];
    [ObservableProperty] public partial ChartModel? Chart { get; private set; }

    public void Apply(Widget widget)
    {
        if (ReferenceEquals(widget, Widget)) return;
        var optionsChanged = !widget.Options.Equals(Widget.Options);
        Widget = widget;
        if (optionsChanged) Bind();
        else Place(widget);
    }

    /// <summary>Mostra a posição provisória durante o arraste, sem alterar o componente.</summary>
    public void Place(Widget widget) => (X, Y, Width, Height) = (widget.X, widget.Y, widget.Width, widget.Height);

    /// <summary>Religa às variáveis, depois de editar o componente ou o cadastro.</summary>
    public void Bind()
    {
        Place(Widget);
        Items = [.. Options.VariableIds.Select(_catalog.Find).OfType<ReportSource>().Where(s => Definition.IsCompatible(s.Variable)).Select(s => new VariableItem(s.Device, s.Variable))];
        Title = Options.Title.Length > 0 ? Options.Title : Items.Count switch { 0 => Definition.NeedsVariable || Widget.Type == WidgetType.AlarmList ? Definition.Name : "", 1 => Items[0].Name, _ => string.Join(", ", Items.Select(i => i.Name)) };
        Message = Definition.NeedsVariable && Items.Count == 0 ? "Escolha uma variável" : null;
        Chart = null;
        _nextHistory = default;
        OnPropertyChanged(string.Empty);
        Tick(DateTime.UtcNow);
    }

    public void Tick(DateTime nowUtc)
    {
        foreach (var item in Items) item.Update(_live, nowUtc);
        if (Widget.Type == WidgetType.AlarmList)
        {
            var alarms = _live.PendingAlarms.Where(a => a.IsPending).OrderByDescending(a => a.IsActive).ThenByDescending(a => a.ActivatedAtUtc).Take(30).Select(a => new AlarmLine(a)).ToList();
            if (!alarms.SequenceEqual(Alarms)) Alarms = alarms;
            return;
        }
        if (Item is not { } first) return;

        if (Items.Count == 1)
        {
            (StatusText, Status) = (first.StatusText, first.Status);
            ShowStatus = first.Status != StatusKind.Good;
        }
        else
        {
            ShowStatus = false;
        }

        var snapshot = first.Snapshot;
        var variable = first.Variable;
        var decimals = Options.Decimals ?? Present.Decimals(variable);
        var unit = Options.Unit.Length > 0 ? Options.Unit : variable.Unit;
        var current = snapshot is { IsCurrent: true } && first.IsEnabled;
        Value = current ? snapshot!.Value : null;
        ValueText = !current ? Present.NoValue : variable.Type == VariableType.Discrete || Widget.Type == WidgetType.DigitalState ? State(snapshot!, variable) : snapshot!.Value is { } v ? Present.Number(v, decimals) : Present.NoValue;
        UnitText = current && Widget.Type != WidgetType.DigitalState ? unit : "";
        Note = first.LastKnownText;
        ValueColor = ColorOf(Value, first);

        switch (Widget.Type)
        {
            case WidgetType.Gauge or WidgetType.LevelBar or WidgetType.Tank or WidgetType.Thermometer:
                (Minimum, Maximum) = Scale(variable);
                (MinimumText, MaximumText) = (Present.Number(Minimum, ScaleDecimals()), Present.Number(Maximum, ScaleDecimals()));
                break;
            case WidgetType.Counter when snapshot?.Counter is { } c:
                Facts = [new("Hoje", Quantity(c.Today)), new(c.ShiftName, Quantity(c.Shift)), new("Mês", Quantity(c.Month)), new("Última hora", Quantity(c.LastHour))];
                break;
            case WidgetType.HourMeter when snapshot?.HourMeter is { } h:
                Facts =
                [
                    new("Estado", current ? State(snapshot, variable) : Present.NoValue), new("Hoje", Present.Hours(h.TodayOn)), new("Partidas", h.Starts.ToString("N0")),
                    new("Manutenção", h.HoursToMaintenance is { } left ? left > 0 ? $"em {Present.Number(left, 0)} h" : "vencida" : "Não definida")
                ];
                break;
            case WidgetType.GoalProgress:
                var today = snapshot?.Counter?.Today ?? 0;
                if (variable.Digital?.DailyGoal is not { } goal)
                {
                    Message = "Defina a meta diária na configuração da variável";
                    break;
                }
                Progress = Math.Clamp(today / goal * 100, 0, 100);
                ValueText = current ? $"{today / goal:P0}" : Present.NoValue;
                UnitText = "";
                Note = $"{Quantity(today)} de {Quantity(goal)} {unit}";
                break;
            case WidgetType.BarChart:
                Bars = [.. Items.Select(BuildBar)];
                break;
        }

        if (!Definition.UsesHistory || nowUtc < _nextHistory || _loading) return;
        _nextHistory = nowUtc.AddSeconds(Options.HistoryHours <= 1 ? 5 : Options.HistoryHours <= 24 ? 30 : 300);
        _ = LoadHistoryAsync(nowUtc);

        string Quantity(double value) => Present.Number(value, decimals);
        int ScaleDecimals() => Math.Abs(Maximum - Minimum) >= 10 ? 0 : decimals;
    }

    private static string State(VariableSnapshot snapshot, Variable variable) => snapshot.State is { } on ? Present.State(on, variable) : Present.NoValue;

    private (double, double) Scale(Variable variable)
    {
        var analog = variable.Analog!;
        var (min, max) = (Options.ScaleMin ?? Math.Min(analog.ScaleMin, analog.ScaleMax), Options.ScaleMax ?? Math.Max(analog.ScaleMin, analog.ScaleMax));
        return max > min ? (min, max) : (min, min + 1);
    }

    private string ColorOf(double? value, VariableItem item) => value switch
    {
        null => "#94A3B8",
        _ when item.IsInAlarm => "#DC2626",
        { } v when v > Options.WarningHigh || v < Options.WarningLow => "#D97706",
        _ => item.StateColor is { } color && Widget.Type == WidgetType.DigitalState ? color : Color
    };

    private BarLine BuildBar(VariableItem item)
    {
        if (item.Snapshot is not { IsCurrent: true, Value: { } value }) return new(item.Name, Present.NoValue, 0);
        double min = 0, max;
        if (item.Variable.Analog is { } analog) (min, max) = (Math.Min(analog.ScaleMin, analog.ScaleMax), Math.Max(analog.ScaleMin, analog.ScaleMax));
        // Totais não têm escala própria: a referência é o maior valor da mesma unidade.
        else max = Items.Where(i => i.Variable.Unit == item.Variable.Unit).Max(i => i.Snapshot?.Value ?? 0);
        var text = $"{Present.Number(value, Options.Decimals ?? Present.Decimals(item.Variable))} {(Options.Unit.Length > 0 ? Options.Unit : item.Variable.Unit)}";
        return new(item.Name, text.Trim(), max > min ? Math.Clamp((value - min) / (max - min), 0, 1) : 0);
    }

    private async Task LoadHistoryAsync(DateTime nowUtc)
    {
        _loading = true;
        var (options, items) = (Options, Items);
        var from = nowUtc.AddHours(-options.HistoryHours);
        try
        {
            ChartModel? chart = null;
            switch (Widget.Type)
            {
                case WidgetType.LineChart:
                    var series = await Task.Run(async () =>
                    {
                        var list = new List<HistorySeries>();
                        foreach (var item in items) list.Add(await _history.GetSeriesAsync(item.Variable, from, nowUtc));
                        return list;
                    });
                    chart = ChartFactory.Trend([.. series.Select((s, i) => new ChartLine(items[i].Name, SeriesColor(i), s, options.Decimals))], from, nowUtc, options.ScaleMin, options.ScaleMax);
                    break;
                case WidgetType.ProductionChart:
                    var variable = items[0].Variable;
                    var points = await Task.Run(() => _history.GetPeriodsAsync(variable, from, nowUtc, options.HistoryHours <= 48 ? PeriodGrouping.Hour : PeriodGrouping.Day));
                    chart = ChartFactory.Columns([(items[0].Name, Color, variable, points)]);
                    break;
                case WidgetType.Availability:
                    var totals = await Task.Run(() => _history.GetPeriodsAsync(items[0].Variable, from, nowUtc, PeriodGrouping.Day));
                    var (on, off) = (totals.Sum(t => t.Total.RunSeconds), totals.Sum(t => t.Total.OffSeconds));
                    if (!ReferenceEquals(options, Options)) return;
                    Progress = on + off > 0 ? on / (on + off) * 100 : 0;
                    Facts = [new("Disponibilidade", on + off > 0 ? $"{Progress:0.0}%" : Present.NoValue), new("Ligado", Present.Hours(TimeSpan.FromSeconds(on))), new("Desligado", Present.Hours(TimeSpan.FromSeconds(off)))];
                    break;
            }
            // Se o componente mudou durante a consulta, o resultado antigo não serve mais.
            if (chart is not null && ReferenceEquals(options, Options)) Chart = chart;
        }
        catch (Exception)
        {
            _nextHistory = nowUtc.AddMinutes(1);
            Message = "Não foi possível consultar o histórico";
        }
        finally
        {
            _loading = false;
        }

        string SeriesColor(int index) => index == 0 ? Color : ChartTheme.SeriesColors.Skip(1).Where(c => c != options.Color).ElementAt((index - 1) % (ChartTheme.SeriesColors.Count - 2));
    }
}
