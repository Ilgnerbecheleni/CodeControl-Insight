using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Devices;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Desktop.Controls;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages;

/// <summary>Dispositivo com situação ao vivo.</summary>
public sealed partial class DeviceItem(Device device) : ObservableObject
{
    public Device Device { get; } = device;
    public Guid Id => Device.Id;
    public string Name => Device.Name;
    public string Location => Device.Location;
    public string HardwareText => Device.HardwareId ?? "Nenhuma placa associada";
    public bool IsPaired => Device.IsPaired;
    public string PairedText => Present.DateTimeText(Device.PairedAtUtc);
    public string FirmwareText => Device.FirmwareVersion ?? "Não informado";
    public IReadOnlyList<VariableItem> Channels { get; } = [.. device.Variables.OrderBy(v => v.Channel, StringComparer.Ordinal).Select(v => new VariableItem(device, v))];

    [ObservableProperty] public partial string StatusText { get; private set; } = "";
    [ObservableProperty] public partial StatusKind Status { get; private set; }
    [ObservableProperty] public partial string SeenText { get; private set; } = "";
    [ObservableProperty] public partial DeviceSnapshot? Snapshot { get; private set; }
    [ObservableProperty] public partial string RssiText { get; private set; } = "";
    [ObservableProperty] public partial string UptimeText { get; private set; } = "";

    public void Update(ILiveData live, DateTime nowUtc)
    {
        Snapshot = live.Device(Id);
        (StatusText, Status) = Present.Device(IsPaired ? Snapshot.State : DeviceConnectionState.NotPaired);
        SeenText = IsPaired ? Present.Ago(Snapshot.LastSeenUtc, nowUtc) : "";
        RssiText = Snapshot.Rssi is { } rssi ? $"{rssi} dBm ({(rssi >= -60 ? "forte" : rssi >= -75 ? "médio" : "fraco")})" : Present.NoValue;
        UptimeText = Present.Hours(Snapshot.UptimeSeconds is { } s ? TimeSpan.FromSeconds(s) : null);
        foreach (var channel in Channels) channel.Update(live, nowUtc);
    }
}

public sealed partial class DevicesViewModel(IShell shell, DeviceCatalog catalog, DeviceService service, ILiveData live, SessionService session, PanelFactory panels) : PageViewModel(shell)
{
    public override string Title => "Dispositivos";
    public override string Subtitle => "Placas CodeControl Acquisition e suas entradas";
    public bool CanConfigure => session.Can(Permission.Configure);

    [ObservableProperty] public partial IReadOnlyList<DeviceItem> Devices { get; private set; } = [];
    [ObservableProperty] public partial DeviceItem? Selected { get; set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool HasDevices { get; private set; }

    partial void OnSearchChanged(string value) => Reload();
    partial void OnSelectedChanged(DeviceItem? value) => value?.Update(live, DateTime.UtcNow);

    public override Task EnterAsync(object? argument)
    {
        catalog.Changed -= Reload;
        catalog.Changed += Reload;
        Reload();
        if (argument is Guid id) Selected = Devices.FirstOrDefault(d => d.Id == id) ?? Selected;
        return Task.CompletedTask;
    }

    public override void Leave() => catalog.Changed -= Reload;

    public override void Tick(DateTime nowUtc)
    {
        foreach (var device in Devices) device.Update(live, nowUtc);
    }

    private void Reload()
    {
        var selected = Selected?.Id;
        HasDevices = catalog.Devices.Count > 0;
        Devices = [.. catalog.Devices
            .Where(d => $"{d.Name} {d.Location} {d.HardwareId}".Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => new DeviceItem(d))];
        Tick(DateTime.UtcNow);
        Selected = Devices.FirstOrDefault(d => d.Id == selected) ?? Devices.FirstOrDefault();
    }

    [RelayCommand]
    private void Add() => Shell.OpenPanel(panels.AddDevice());

    [RelayCommand]
    private void Edit() => Shell.OpenPanel(panels.EditDevice(Selected!.Device));

    [RelayCommand]
    private void Pair() => Shell.OpenPanel(panels.PairBoard(Selected!.Device));

    [RelayCommand]
    private void ConfigureChannel(VariableItem item) =>
        Shell.OpenPanel(CanConfigure ? panels.ConfigureVariable(item.Device, item.Variable) : panels.Details(item.Device, item.Variable));

    [RelayCommand]
    private async Task IdentifyAsync()
    {
        var done = false;
        if (await RunAsync(async () => done = await service.IdentifyAsync(Selected!.Device.HardwareId!)))
            Shell.Toast(done ? "O LED da placa está piscando." : "A placa não respondeu ao pedido de identificação.", done ? ToastKind.Info : ToastKind.Error);
    }

    [RelayCommand]
    private async Task UnpairAsync()
    {
        var device = Selected!.Device;
        if (!await Shell.ConfirmAsync(new("Desassociar a placa?", $"\"{device.Name}\" deixa de receber dados até outra placa ser associada. As configurações e o histórico são mantidos.", "Desassociar", true))) return;
        await RunAsync(() => service.UnpairAsync(device.Id), "Placa desassociada.");
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        var device = Selected!.Device;
        if (!await Shell.ConfirmAsync(new("Excluir o dispositivo?", $"\"{device.Name}\", suas variáveis, os alarmes e todo o histórico delas serão apagados. Essa ação não pode ser desfeita.", "Excluir", true))) return;
        await RunAsync(() => service.DeleteAsync(device.Id), "Dispositivo excluído.");
    }
}
