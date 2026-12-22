using CodeControl.Insight.Application.Devices;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain.Devices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages.Panels;

public sealed partial class DevicePanel(IShell shell, DeviceService service, Device device) : PanelViewModel(shell)
{
    public override string Title => "Editar dispositivo";
    public override string Subtitle => device.HardwareId ?? "Sem placa associada";
    public bool IsPaired => device.IsPaired;

    [ObservableProperty] public partial string Name { get; set; } = device.Name;
    [ObservableProperty] public partial string Location { get; set; } = device.Location;
    [ObservableProperty] public partial string PublishInterval { get; set; } = "1";

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (await RunAsync(() => service.RenameAsync(device.Id, Name, Location), "Dispositivo atualizado.")) Shell.ClosePanel();
    }

    [RelayCommand]
    private async Task SendIntervalAsync()
    {
        var result = BoardConfigurationResult.NotNeeded;
        var ok = await RunAsync(async () =>
        {
            var reader = new FormReader();
            var seconds = reader.Integer("PublishInterval", PublishInterval);
            reader.ThrowIfInvalid();
            result = await service.SendConfigurationAsync(device, seconds);
        });
        if (ok) BoardMessages.Show(Shell, result, "Intervalo aplicado na placa.");
    }
}

internal static class BoardMessages
{
    public static void Show(IShell shell, BoardConfigurationResult result, string applied)
    {
        switch (result)
        {
            case BoardConfigurationResult.NotSupported:
                shell.Toast("Salvo. O firmware desta placa não aceita configuração remota: ajuste a borda de contagem na página dela.", ToastKind.Info);
                break;
            case BoardConfigurationResult.NotConfirmed:
                shell.Toast("Salvo aqui, mas a placa não confirmou. Verifique se ela está online e salve novamente.", ToastKind.Error);
                break;
            default:
                shell.Toast(applied);
                break;
        }
    }
}
