using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Dashboards;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages;

public sealed record AlarmLine(AlarmEvent Event)
{
    public string Name => Event.Name;
    public string Source => Event.Source;
    public string Detail => Event.Detail;
    public string Priority => Options.Priority(Event.Priority);
    public string Time => Present.DateTimeText(Event.ActivatedAtUtc);
    public string NormalizedText => Event.IsActive ? "" : Present.DateTimeText(Event.NormalizedAtUtc);
    public string AcknowledgedText => Event.AcknowledgedAtUtc is null ? "" : $"{Event.AcknowledgedBy}, {Present.DateTimeText(Event.AcknowledgedAtUtc)}";
    public bool CanAcknowledge => Event.AcknowledgedAtUtc is null;
    public string State => Event.IsActive ? CanAcknowledge ? "Ativo" : "Ativo, reconhecido" : CanAcknowledge ? "Normalizado, não reconhecido" : "Encerrado";
    public Controls.StatusKind Kind => Event.IsActive ? Event.Priority == AlarmPriority.Low ? Controls.StatusKind.Warning : Controls.StatusKind.Danger : CanAcknowledge ? Controls.StatusKind.Warning : Controls.StatusKind.Neutral;
}

public sealed partial class OverviewViewModel(
    IShell shell, DeviceCatalog catalog, ILiveData live, SessionService session, ConfigurationService configuration, INetworkInfo network,
    DashboardService dashboards, IDesktop desktop, PanelFactory panels) : PageViewModel(shell)
{
    private long _alarmVersion = -1;

    public override string Title => "Visão geral";
    public override string Subtitle => session.Current is { } user ? $"{Greeting()}, {user.DisplayName.Split(' ')[0]}" : "";
    public bool CanConfigure => session.Can(Permission.Configure);

    [ObservableProperty] public partial bool HasDevices { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<DeviceItem> Devices { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<VariableItem> Favorites { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<AlarmLine> Alarms { get; private set; } = [];
    [ObservableProperty] public partial string OnlineText { get; private set; } = "";
    [ObservableProperty] public partial int OfflineCount { get; private set; }
    [ObservableProperty] public partial int AlarmCount { get; private set; }
    [ObservableProperty] public partial int FaultCount { get; private set; }
    [ObservableProperty] public partial string? HomeDashboard { get; private set; }

    [ObservableProperty] public partial string BrokerAddress { get; private set; } = "";
    [ObservableProperty] public partial string BrokerUser { get; private set; } = "";
    [ObservableProperty] public partial string BrokerPassword { get; private set; } = "";
    [ObservableProperty] public partial bool ShowBroker { get; private set; }

    public override async Task EnterAsync(object? argument)
    {
        catalog.Changed -= Reload;
        catalog.Changed += Reload;
        Reload();
        HomeDashboard = (await Task.Run(() => dashboards.ListAsync())).FirstOrDefault(d => d.IsHome)?.Name;
    }

    public override void Leave() => catalog.Changed -= Reload;

    private void Reload()
    {
        HasDevices = catalog.Devices.Count > 0;
        Devices = [.. catalog.Devices.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => new DeviceItem(d))];
        Favorites = [.. Devices.SelectMany(d => d.Channels).Where(c => c.IsFavorite && c.IsEnabled)];
        var broker = configuration.Get<InternalBrokerSettings>();
        ShowBroker = !HasDevices && broker.Enabled && CanConfigure;
        if (ShowBroker)
        {
            BrokerAddress = $"{network.LocalAddresses().FirstOrDefault()?.Address ?? "127.0.0.1"}:{broker.Port}";
            (BrokerUser, BrokerPassword) = (broker.UserName, configuration.Reveal(broker.PasswordProtected));
        }
        Tick(DateTime.UtcNow);
    }

    public override void Tick(DateTime nowUtc)
    {
        foreach (var device in Devices) device.Update(live, nowUtc);
        var paired = Devices.Where(d => d.IsPaired).ToList();
        OnlineText = $"{paired.Count(d => d.Snapshot?.State == DeviceConnectionState.Online)} de {paired.Count}";
        OfflineCount = paired.Count(d => d.Snapshot?.State == DeviceConnectionState.Offline);
        FaultCount = Devices.SelectMany(d => d.Channels).Count(c => c.IsEnabled && c.Snapshot is { IsCurrent: true, Quality: Domain.DataQuality.UnderRange or Domain.DataQuality.OverRange });
        AlarmCount = live.PendingAlarms.Count(a => a.IsPending);
        if (live.AlarmVersion == _alarmVersion) return;
        _alarmVersion = live.AlarmVersion;
        Alarms = [.. live.PendingAlarms.Where(a => a.IsPending).OrderByDescending(a => a.IsActive).ThenByDescending(a => a.ActivatedAtUtc).Take(6).Select(a => new AlarmLine(a))];
    }

    private static string Greeting() => DateTime.Now.Hour switch { < 5 => "Boa noite", < 12 => "Bom dia", < 18 => "Boa tarde", _ => "Boa noite" };

    [RelayCommand] private void AddDevice() => Shell.OpenPanel(panels.AddDevice());
    [RelayCommand] private void OpenDevice(DeviceItem device) => Shell.Navigate("devices", device.Id);
    [RelayCommand] private void OpenVariable(VariableItem item) => Shell.OpenPanel(panels.Details(item.Device, item.Variable));
    [RelayCommand] private void OpenAlarms() => Shell.Navigate("alarms");
    [RelayCommand] private void OpenFaults() => Shell.Navigate("monitoring", MonitoringFilter.Alarm);
    [RelayCommand] private void OpenOffline() => Shell.Navigate("monitoring", MonitoringFilter.Offline);
    [RelayCommand] private void OpenMonitoring() => Shell.Navigate("monitoring", MonitoringFilter.All);
    [RelayCommand] private void OpenHome() => Shell.Navigate("dashboards", "home");

    [RelayCommand]
    private void Copy(string text) => Shell.Toast(desktop.Copy(text) ? "Copiado." : "Não foi possível copiar agora. Tente novamente.", ToastKind.Info);
}
