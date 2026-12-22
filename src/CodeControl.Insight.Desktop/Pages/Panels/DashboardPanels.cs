using CodeControl.Insight.Application.History;
using CodeControl.Insight.Dashboards;
using CodeControl.Insight.Desktop.Mvvm;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages.Panels;

public sealed record TemplateItem(DashboardTemplate? Template)
{
    public string Name => Template?.Name ?? "Em branco";
    public string Description => Template?.Description ?? "Comece do zero e arraste os componentes";
}

/// <summary>Posição de um modelo e a variável escolhida para ela.</summary>
public sealed partial class SlotItem(TemplateSlot slot, IReadOnlyList<ReportSource> options) : ObservableObject
{
    public string Key => slot.Key;
    public string Label => slot.Label;
    public IReadOnlyList<ReportSource> Options { get; } = options;
    public bool HasOptions => Options.Count > 0;
    [ObservableProperty] public partial ReportSource? Selected { get; set; }
}

public sealed partial class NewDashboardPanel : PanelViewModel
{
    private readonly DashboardService _service;
    private readonly DeviceCatalog _catalog;
    private readonly Func<Dashboard, Task> _created;

    public NewDashboardPanel(IShell shell, DashboardService service, DeviceCatalog catalog, Func<Dashboard, Task> created) : base(shell)
    {
        (_service, _catalog, _created) = (service, catalog, created);
        Templates = [new(null), .. DashboardTemplates.Items.Select(t => new TemplateItem(t))];
        Selected = Templates[0];
    }

    public override string Title => "Novo dashboard";
    public IReadOnlyList<TemplateItem> Templates { get; }

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial TemplateItem Selected { get; set; }
    [ObservableProperty] public partial IReadOnlyList<SlotItem> Slots { get; private set; } = [];

    partial void OnSelectedChanged(TemplateItem oldValue, TemplateItem newValue)
    {
        if (newValue.Template is not { } template)
        {
            Slots = [];
            if (Name == oldValue?.Name) Name = "";
            return;
        }
        if (Name.Length == 0 || Name == oldValue?.Name) Name = template.Name;
        var suggested = template.Suggest(_catalog.Variables.Select(v => v.Variable));
        Slots = [.. template.Slots.Select(slot =>
        {
            var options = _catalog.Variables.Where(v => v.Variable.IsEnabled && slot.Accepts(v.Variable)).ToList();
            return new SlotItem(slot, options) { Selected = suggested.TryGetValue(slot.Key, out var variable) ? options.First(o => o.Variable.Id == variable.Id) : null };
        })];
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        Dashboard? dashboard = null;
        var variables = Slots.Where(s => s.Selected is not null).ToDictionary(s => s.Key, s => s.Selected!.Variable);
        if (!await RunAsync(async () => dashboard = await _service.CreateAsync(Name, Selected.Template?.Build(variables) ?? []), "Dashboard criado.")) return;
        Shell.ClosePanel();
        await _created(dashboard!);
    }
}

public sealed partial class RenameDashboardPanel(IShell shell, DashboardService service, Dashboard dashboard, Action saved) : PanelViewModel(shell)
{
    public override string Title => "Renomear dashboard";
    [ObservableProperty] public partial string Name { get; set; } = dashboard.Name;

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!await RunAsync(() => service.RenameAsync(dashboard, Name), "Dashboard renomeado.")) return;
        Shell.ClosePanel();
        saved();
    }
}
