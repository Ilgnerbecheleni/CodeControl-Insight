using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Devices;
using CodeControl.Insight.Desktop.Controls;
using CodeControl.Insight.Desktop.Mvvm;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages;

public enum MonitoringGroup
{
    None,
    Device,
    Location,
    Quantity
}

public enum MonitoringFilter
{
    All,
    Favorites,
    Alarm,
    Offline
}

/// <summary>Todas as variáveis de todas as placas, em tabela ou cartões, sem recriar as linhas a cada leitura.</summary>
public sealed partial class MonitoringViewModel : PageViewModel
{
    private readonly DeviceCatalog _catalog;
    private readonly DeviceService _service;
    private readonly ILiveData _live;
    private readonly PanelFactory _panels;
    private readonly ObservableCollection<VariableItem> _items = [];

    public MonitoringViewModel(IShell shell, DeviceCatalog catalog, DeviceService service, ILiveData live, PanelFactory panels) : base(shell)
    {
        (_catalog, _service, _live, _panels) = (catalog, service, live, panels);
        View = new ListCollectionView(_items) { Filter = Matches, IsLiveFiltering = true };
        View.LiveFilteringProperties.Add(nameof(VariableItem.Status));
        View.LiveFilteringProperties.Add(nameof(VariableItem.IsInAlarm));
        ApplyGroup();
    }

    public override string Title => "Monitoramento";
    public override string Subtitle => "Valores ao vivo. Este monitoramento é auxiliar e não substitui sistemas de segurança.";
    public ListCollectionView View { get; }

    public IReadOnlyList<Option<MonitoringGroup>> Groups { get; } =
        [new(MonitoringGroup.Device, "Por dispositivo"), new(MonitoringGroup.Location, "Por local"), new(MonitoringGroup.Quantity, "Por grandeza"), new(MonitoringGroup.None, "Sem agrupar")];

    public IReadOnlyList<Option<MonitoringFilter>> Filters { get; } =
        [new(MonitoringFilter.All, "Todas"), new(MonitoringFilter.Favorites, "Favoritas"), new(MonitoringFilter.Alarm, "Em alarme ou com falha"), new(MonitoringFilter.Offline, "Sem leitura atual")];

    [ObservableProperty] public partial MonitoringGroup Group { get; set; } = MonitoringGroup.Device;
    [ObservableProperty] public partial MonitoringFilter Filter { get; set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool ShowCards { get; set; }
    [ObservableProperty] public partial bool HasVariables { get; private set; }
    [ObservableProperty] public partial bool IsEmptyResult { get; private set; }
    [ObservableProperty] public partial string CountText { get; private set; } = "";

    partial void OnGroupChanged(MonitoringGroup value) => ApplyGroup();
    partial void OnFilterChanged(MonitoringFilter value) => Refresh();
    partial void OnSearchChanged(string value) => Refresh();

    public override Task EnterAsync(object? argument)
    {
        if (argument is MonitoringFilter filter) Filter = filter;
        _catalog.Changed -= Reload;
        _catalog.Changed += Reload;
        Reload();
        return Task.CompletedTask;
    }

    public override void Leave() => _catalog.Changed -= Reload;

    public override void Tick(DateTime nowUtc)
    {
        foreach (var item in _items) item.Update(_live, nowUtc);
        IsEmptyResult = HasVariables && View.Count == 0;
        CountText = View.Count == _items.Count ? $"{_items.Count} variáveis" : $"{View.Count} de {_items.Count} variáveis";
    }

    private void Reload()
    {
        var current = _items.ToDictionary(i => i.Id);
        var wanted = _catalog.Variables.Where(s => s.Variable.IsEnabled).ToList();
        foreach (var gone in current.Keys.Except(wanted.Select(w => w.Variable.Id)).ToList()) _items.Remove(current[gone]);
        foreach (var source in wanted)
        {
            if (current.TryGetValue(source.Variable.Id, out var item)) item.Rebind(source.Device, source.Variable);
            else _items.Add(new VariableItem(source.Device, source.Variable));
        }
        HasVariables = _items.Count > 0;
        foreach (var item in _items) item.Update(_live, DateTime.UtcNow);
        Refresh();
    }

    private void Refresh()
    {
        View.Refresh();
        Tick(DateTime.UtcNow);
    }

    private void ApplyGroup()
    {
        using (View.DeferRefresh())
        {
            View.GroupDescriptions.Clear();
            View.SortDescriptions.Clear();
            var property = Group switch
            {
                MonitoringGroup.Device => nameof(VariableItem.DeviceName),
                MonitoringGroup.Location => nameof(VariableItem.Location),
                MonitoringGroup.Quantity => nameof(VariableItem.Quantity),
                _ => null
            };
            if (property is not null)
            {
                View.GroupDescriptions.Add(new PropertyGroupDescription(property));
                View.SortDescriptions.Add(new SortDescription(property, ListSortDirection.Ascending));
            }
            View.SortDescriptions.Add(new SortDescription(nameof(VariableItem.DeviceName), ListSortDirection.Ascending));
            View.SortDescriptions.Add(new SortDescription(nameof(VariableItem.Channel), ListSortDirection.Ascending));
        }
    }

    private bool Matches(object value)
    {
        var item = (VariableItem)value;
        var visible = Filter switch
        {
            MonitoringFilter.Favorites => item.IsFavorite,
            MonitoringFilter.Alarm => item.IsInAlarm || (item.Snapshot?.IsCurrent == true && item.Status == StatusKind.Warning),
            MonitoringFilter.Offline => item.Snapshot?.IsCurrent != true,
            _ => true
        };
        return visible && $"{item.Name} {item.DeviceName} {item.Location} {item.Quantity} {item.Channel}".Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase);
    }

    [RelayCommand]
    private void Open(VariableItem? item)
    {
        if (item is not null) Shell.OpenPanel(_panels.Details(item.Device, item.Variable));
    }

    [RelayCommand]
    private Task ToggleFavoriteAsync(VariableItem item) =>
        RunAsync(() => _service.SetFavoriteAsync(item.Device.Id, item.Id, !item.IsFavorite));
}
