using System.Collections.ObjectModel;
using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.History;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Dashboards;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Desktop.Pages.Panels;
using CodeControl.Insight.Desktop.Shell;
using CodeControl.Insight.Domain.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages;

public sealed partial class DashboardsViewModel(
    IShell shell, ShellViewModel window, DashboardService service, DeviceCatalog catalog, ILiveData live, HistoryService history, SessionService session, IDesktop desktop) : PageViewModel(shell)
{
    private readonly SemaphoreSlim _saving = new(1, 1);
    private UndoHistory<IReadOnlyList<Widget>> _layout = new([]);
    private IReadOnlyList<Widget>? _preview;
    private CancellationTokenSource? _autosave;
    private bool _loading;

    public override string Title => "Dashboards";
    public bool CanConfigure => session.Can(Permission.Configure);
    public ShellViewModel Window => window;
    public IReadOnlyList<WidgetDefinition> Palette => WidgetCatalog.Items;

    [ObservableProperty] public partial IReadOnlyList<Dashboard> Dashboards { get; private set; } = [];
    [ObservableProperty] public partial Dashboard? Current { get; set; }
    [ObservableProperty] public partial bool HasDashboards { get; private set; }
    [ObservableProperty] public partial bool IsLoaded { get; private set; }
    [ObservableProperty] public partial bool IsEmpty { get; private set; }
    [ObservableProperty] public partial bool IsEditing { get; private set; }
    [ObservableProperty] public partial bool CanUndo { get; private set; }
    [ObservableProperty] public partial bool CanRedo { get; private set; }
    [ObservableProperty] public partial string SaveText { get; private set; } = "";
    [ObservableProperty] public partial WidgetViewModel? Selected { get; private set; }
    [ObservableProperty] public partial WidgetEditor? Editor { get; private set; }

    public ObservableCollection<WidgetViewModel> Widgets { get; } = [];

    public override async Task EnterAsync(object? argument)
    {
        catalog.Changed -= Rebind;
        catalog.Changed += Rebind;
        await ReloadAsync(argument is Guid id ? id : argument is string ? null : Current?.Id);
    }

    public override void Leave()
    {
        catalog.Changed -= Rebind;
        window.IsFullScreen = false;
        if (IsEditing) FinishEditing();
    }

    public override void Tick(DateTime nowUtc)
    {
        foreach (var widget in Widgets) widget.Tick(nowUtc);
    }

    private void Rebind()
    {
        foreach (var widget in Widgets) widget.Bind();
    }

    private async Task ReloadAsync(Guid? select)
    {
        var list = await Task.Run(() => service.ListAsync());
        _loading = true;
        Dashboards = [.. list.OrderByDescending(d => d.IsHome).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)];
        Current = Dashboards.FirstOrDefault(d => d.Id == select) ?? Dashboards.FirstOrDefault();
        _loading = false;
        HasDashboards = Dashboards.Count > 0;
        IsLoaded = true;
        Open();
    }

    partial void OnCurrentChanged(Dashboard? value)
    {
        if (!_loading) Open();
    }

    private void Open()
    {
        Select(null);
        _layout = new(Current?.Widgets ?? []);
        Render(_layout.Current);
    }

    /// <summary>Aplica um estado da grade reaproveitando os componentes que continuam na tela.</summary>
    private void Render(IReadOnlyList<Widget> widgets)
    {
        var existing = Widgets.ToDictionary(w => w.Id);
        foreach (var gone in existing.Keys.Except(widgets.Select(w => w.Id)).ToList()) Widgets.Remove(existing[gone]);
        foreach (var widget in widgets)
        {
            if (existing.TryGetValue(widget.Id, out var item)) item.Apply(widget);
            else Widgets.Add(new WidgetViewModel(widget, catalog, live, history));
        }
        IsEmpty = Widgets.Count == 0;
        (CanUndo, CanRedo) = (_layout.CanUndo, _layout.CanRedo);
        if (Selected is not null && !Widgets.Contains(Selected)) Select(null);
    }

    // Edição ---------------------------------------------------------------------------------------------

    [RelayCommand]
    private void Edit()
    {
        IsEditing = true;
        SaveText = "Tudo salvo";
    }

    [RelayCommand]
    private void FinishEditing()
    {
        Select(null);
        IsEditing = false;
        _ = SaveNowAsync();
    }

    public void Select(WidgetViewModel? widget)
    {
        if (Selected is not null) Selected.IsSelected = false;
        Selected = widget;
        if (widget is not null) widget.IsSelected = true;
        Editor = widget is null ? null : new WidgetEditor(widget.Widget, catalog, options => ApplyOptions(widget.Id, options));
    }

    private void ApplyOptions(Guid id, WidgetOptions options)
    {
        var current = _layout.Current.FirstOrDefault(w => w.Id == id);
        if (current is null || current.Options.Equals(options)) return;
        Push([.. _layout.Current.Select(w => w.Id == id ? w with { Options = options } : w)], keepEditor: true);
    }

    private void Push(IReadOnlyList<Widget> widgets, bool keepEditor = false)
    {
        _layout.Push(widgets);
        Render(widgets);
        if (!keepEditor) RefreshEditor();
        ScheduleSave();
    }

    private void RefreshEditor()
    {
        if (Selected is { } selected) Select(selected);
    }

    [RelayCommand]
    private void AddWidget(WidgetType type)
    {
        var definition = WidgetCatalog.Get(type);
        var (x, y) = GridLayout.FindSpace(_layout.Current, definition.DefaultWidth, definition.DefaultHeight);
        AddWidgetAt(type, x, y);
    }

    public void AddWidgetAt(WidgetType type, int x, int y)
    {
        var definition = WidgetCatalog.Get(type);
        // Já começa ligado à primeira variável compatível que ainda não está no painel, para mostrar algo útil.
        var used = _layout.Current.SelectMany(w => w.Options.VariableIds).ToHashSet();
        var candidates = catalog.Variables.Where(s => s.Variable.IsEnabled && definition.IsCompatible(s.Variable)).Select(s => s.Variable.Id).ToList();
        var variable = candidates.Where(id => !used.Contains(id)).Concat(candidates).Take(definition.NeedsVariable ? 1 : 0).ToList();
        var widget = new Widget(Guid.CreateVersion7(), type, x, y, definition.DefaultWidth, definition.DefaultHeight,
            new WidgetOptions { VariableIds = variable, HistoryHours = type is WidgetType.ProductionChart or WidgetType.Availability ? 24 : 1 });
        Push(GridLayout.Place(_layout.Current, widget));
        Select(Widgets.First(w => w.Id == widget.Id));
    }

    /// <summary>Posição provisória enquanto a pessoa arrasta ou redimensiona.</summary>
    public void Preview(WidgetViewModel item, int x, int y, int width, int height)
    {
        _preview = GridLayout.Place(_layout.Current, item.Widget with { X = x, Y = y, Width = width, Height = height });
        foreach (var widget in _preview) Widgets.FirstOrDefault(w => w.Id == widget.Id)?.Place(widget);
    }

    public void CommitPreview()
    {
        if (_preview is not { } preview) return;
        _preview = null;
        if (!preview.SequenceEqual(_layout.Current)) Push(preview, keepEditor: true);
    }

    public void Nudge(int dx, int dy, bool resize)
    {
        if (Selected?.Widget is not { } w) return;
        var moved = GridLayout.Clamp(resize ? w with { Width = w.Width + dx, Height = w.Height + dy } : w with { X = w.X + dx, Y = w.Y + dy });
        if (moved != w) Push(GridLayout.Place(_layout.Current, moved), keepEditor: true);
    }

    [RelayCommand]
    private void DeleteWidget()
    {
        if (Selected is not { } selected) return;
        Push([.. _layout.Current.Where(w => w.Id != selected.Id)]);
    }

    [RelayCommand]
    private void DuplicateWidget()
    {
        if (Selected?.Widget is not { } w) return;
        var (x, y) = GridLayout.FindSpace(_layout.Current, w.Width, w.Height);
        var copy = w with { Id = Guid.CreateVersion7(), X = x, Y = y };
        Push(GridLayout.Place(_layout.Current, copy));
        Select(Widgets.First(i => i.Id == copy.Id));
    }

    [RelayCommand]
    private void Undo() => Restore(_layout.CanUndo, _layout.Undo);

    [RelayCommand]
    private void Redo() => Restore(_layout.CanRedo, _layout.Redo);

    private void Restore(bool possible, Func<IReadOnlyList<Widget>> move)
    {
        if (!possible) return;
        Render(move());
        RefreshEditor();
        ScheduleSave();
    }

    // Gravação automática --------------------------------------------------------------------------------

    private void ScheduleSave()
    {
        SaveText = "Salvando…";
        _autosave?.Cancel();
        var cancel = _autosave = new CancellationTokenSource();
        _ = DelayAsync();

        async Task DelayAsync()
        {
            try
            {
                await Task.Delay(800, cancel.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await SaveNowAsync();
        }
    }

    private async Task SaveNowAsync()
    {
        _autosave?.Cancel();
        if (Current is not { } dashboard || ReferenceEquals(dashboard.Widgets, _layout.Current)) return;
        var widgets = _layout.Current;
        await _saving.WaitAsync();
        try
        {
            await Task.Run(() => service.SaveWidgetsAsync(dashboard, widgets));
            SaveText = "Tudo salvo";
        }
        catch (Exception ex)
        {
            SaveText = "Não foi possível salvar";
            Shell.Report(ex);
        }
        finally
        {
            _saving.Release();
        }
    }

    // Gerenciamento --------------------------------------------------------------------------------------

    [RelayCommand]
    private void Create() => Shell.OpenPanel(new NewDashboardPanel(Shell, service, catalog, async dashboard =>
    {
        await ReloadAsync(dashboard.Id);
        Edit();
    }));

    [RelayCommand]
    private void Rename()
    {
        if (Current is { } dashboard) Shell.OpenPanel(new RenameDashboardPanel(Shell, service, dashboard, () => _ = ReloadAsync(dashboard.Id)));
    }

    [RelayCommand]
    private async Task DuplicateAsync()
    {
        Dashboard? copy = null;
        await SaveNowAsync();
        if (await RunAsync(async () => copy = await service.DuplicateAsync(Current!), "Dashboard duplicado.")) await ReloadAsync(copy!.Id);
    }

    [RelayCommand]
    private async Task SetHomeAsync()
    {
        if (await RunAsync(() => service.SetHomeAsync(Current!), "Este é o dashboard inicial.")) await ReloadAsync(Current!.Id);
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (Current is not { } dashboard || !await Shell.ConfirmAsync(new("Excluir o dashboard?", $"\"{dashboard.Name}\" será apagado. As variáveis e o histórico não mudam.", "Excluir", true))) return;
        if (!await RunAsync(() => service.DeleteAsync(dashboard), "Dashboard excluído.")) return;
        _autosave?.Cancel();
        IsEditing = false;
        await ReloadAsync(null);
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        await SaveNowAsync();
        if (Current is not { } dashboard || desktop.AskSave("Exportar dashboard", $"{dashboard.Name}.json", "Dashboard do Insight (*.json)|*.json") is not { } path) return;
        await RunAsync(async () => await System.IO.File.WriteAllTextAsync(path, await service.ExportAsync(dashboard)), "Dashboard exportado.");
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (desktop.AskOpen("Importar dashboard", "Dashboard do Insight (*.json)|*.json") is not { } path) return;
        Dashboard? imported = null;
        var missing = 0;
        if (!await RunAsync(async () => (imported, missing) = await service.ImportAsync(await System.IO.File.ReadAllTextAsync(path)))) return;
        await ReloadAsync(imported!.Id);
        Shell.Toast(missing == 0 ? "Dashboard importado." : $"Dashboard importado. {missing} variáveis não existem aqui: escolha substitutas em Editar.", missing == 0 ? ToastKind.Success : ToastKind.Info);
    }

    [RelayCommand]
    private void FullScreen() => window.IsFullScreen = !window.IsFullScreen;
}
