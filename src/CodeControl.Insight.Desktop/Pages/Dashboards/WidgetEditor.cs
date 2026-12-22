using CodeControl.Insight.Application.History;
using CodeControl.Insight.Dashboards;
using CodeControl.Insight.Desktop.Mvvm;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CodeControl.Insight.Desktop.Pages;

public sealed partial class VariableChoice(ReportSource source, Action changed) : ObservableObject
{
    public ReportSource Source { get; } = source;
    public int Id => Source.Variable.Id;
    public string Label => Source.Label;
    [ObservableProperty] public partial bool IsChecked { get; set; }
    partial void OnIsCheckedChanged(bool value) => changed();
}

/// <summary>Propriedades do componente selecionado. Cada alteração vale na hora e pode ser desfeita.</summary>
public sealed partial class WidgetEditor : ObservableObject
{
    private readonly Action<WidgetOptions> _apply;
    private readonly WidgetOptions _source;
    private readonly bool _ready;

    public WidgetEditor(Widget widget, DeviceCatalog catalog, Action<WidgetOptions> apply)
    {
        _apply = apply;
        Definition = WidgetCatalog.Get(widget.Type);
        var o = _source = widget.Options;
        Choices = [.. catalog.Variables.Where(s => Definition.IsCompatible(s.Variable) && s.Variable.IsEnabled)
            .Select(s => new VariableChoice(s, Changed) { IsChecked = o.VariableIds.Contains(s.Variable.Id) })];
        Single = Choices.FirstOrDefault(c => c.Id == o.VariableIds.FirstOrDefault());
        (Title, Text, Unit, Color, Decimals, HistoryHours) = (o.Title, o.Text, o.Unit, o.Color, o.Decimals, o.HistoryHours);
        (ScaleMin, ScaleMax, WarningLow, WarningHigh) = (FormReader.Text(o.ScaleMin), FormReader.Text(o.ScaleMax), FormReader.Text(o.WarningLow), FormReader.Text(o.WarningHigh));
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not nameof(Error)) Changed();
        };
        _ready = true;
    }

    public WidgetDefinition Definition { get; }
    public IReadOnlyList<VariableChoice> Choices { get; }
    public bool HasNoChoices => Definition.NeedsVariable && Choices.Count == 0;
    public bool UsesSingle => Definition.MaxVariables == 1 && Choices.Count > 0;
    public bool UsesMultiple => Definition.MaxVariables > 1 && Choices.Count > 0;
    public string MultipleLabel => $"Variáveis (até {Definition.MaxVariables})";
    public bool UsesTitle => Definition.Type is not (WidgetType.Separator or WidgetType.Text);

    public IReadOnlyList<Option<int?>> DecimalOptions { get; } = [new(null, "Da variável"), .. Options.Decimals.Select(d => new Option<int?>(d, d.ToString()))];
    public IReadOnlyList<Option<int>> HistoryOptions { get; } = [new(1, "Última hora"), new(8, "Últimas 8 horas"), new(24, "Últimas 24 horas"), new(168, "Últimos 7 dias"), new(720, "Últimos 30 dias")];

    [ObservableProperty] public partial VariableChoice? Single { get; set; }
    [ObservableProperty] public partial string Title { get; set; }
    [ObservableProperty] public partial string Text { get; set; }
    [ObservableProperty] public partial string Unit { get; set; }
    [ObservableProperty] public partial string Color { get; set; }
    [ObservableProperty] public partial int? Decimals { get; set; }
    [ObservableProperty] public partial int HistoryHours { get; set; }
    [ObservableProperty] public partial string ScaleMin { get; set; }
    [ObservableProperty] public partial string ScaleMax { get; set; }
    [ObservableProperty] public partial string WarningLow { get; set; }
    [ObservableProperty] public partial string WarningHigh { get; set; }
    [ObservableProperty] public partial string? Error { get; private set; }

    private void Changed()
    {
        if (!_ready) return;
        var reader = new FormReader();
        var checkedIds = Choices.Where(c => c.IsChecked).Select(c => c.Id).ToList();
        if (Definition.MaxVariables > 1 && checkedIds.Count > Definition.MaxVariables)
        {
            Error = $"Este componente aceita até {Definition.MaxVariables} variáveis.";
            return;
        }
        var options = _source with
        {
            // Preserva a ordem de escolha, que define as cores das séries.
            VariableIds = Definition.MaxVariables > 1 ? [.. _source.VariableIds.Where(checkedIds.Contains), .. checkedIds.Except(_source.VariableIds)] : Single is { } one ? [one.Id] : [],
            Title = Title.Trim(), Text = Text, Unit = Unit.Trim(), Color = Color ?? _source.Color, Decimals = Decimals, HistoryHours = HistoryHours,
            ScaleMin = reader.Optional("s", ScaleMin), ScaleMax = reader.Optional("s", ScaleMax), WarningLow = reader.Optional("s", WarningLow), WarningHigh = reader.Optional("s", WarningHigh)
        };
        try
        {
            reader.ThrowIfInvalid();
        }
        catch (Domain.ValidationException)
        {
            Error = "Use somente números na escala e nas faixas.";
            return;
        }
        Error = options is { ScaleMin: { } min, ScaleMax: { } max } && min >= max ? "O fim da escala deve ser maior que o início."
            : options is { WarningLow: { } low, WarningHigh: { } high } && low >= high ? "A faixa superior deve ser maior que a inferior."
            : null;
        if (Error is null) _apply(options);
    }
}
