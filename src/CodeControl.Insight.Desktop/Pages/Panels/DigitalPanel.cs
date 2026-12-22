using CodeControl.Insight.Application.Devices;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain.Devices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages.Panels;

/// <summary>Configuração de uma entrada digital. A tela mostra somente os campos do modo escolhido.</summary>
public sealed partial class DigitalPanel : PanelViewModel
{
    private readonly DeviceService _service;
    private readonly Device _device;
    private readonly Variable _variable;

    public DigitalPanel(IShell shell, DeviceService service, Device device, Variable variable) : base(shell)
    {
        (_service, _device, _variable) = (service, device, variable);
        var s = variable.Digital!;
        (Name, IsEnabled, Mode, HistoryEnabled, Invert) = (variable.Name, variable.IsEnabled, s.Mode, s.HistoryEnabled, s.Invert);
        (ActiveText, InactiveText, ActiveColor, InactiveColor) = (s.ActiveText, s.InactiveText, s.ActiveColor, s.InactiveColor);
        (Edge, Factor, Unit, DailyGoal, InitialValue) = (s.Edge, FormReader.Text(s.Factor), s.Unit, FormReader.Text(s.DailyGoal), FormReader.Text(s.InitialValue));
        MaintenanceHours = FormReader.Text(s.MaintenanceHours);
    }

    public override string Title => $"Configurar {_variable.Channel}";
    public override string Subtitle => $"{_device.Name} · entrada digital";

    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial bool IsEnabled { get; set; }
    [ObservableProperty] public partial DigitalMode Mode { get; set; }
    [ObservableProperty] public partial bool HistoryEnabled { get; set; }
    [ObservableProperty] public partial bool Invert { get; set; }
    [ObservableProperty] public partial string ActiveText { get; set; }
    [ObservableProperty] public partial string InactiveText { get; set; }
    [ObservableProperty] public partial string ActiveColor { get; set; }
    [ObservableProperty] public partial string InactiveColor { get; set; }
    [ObservableProperty] public partial CountEdge Edge { get; set; }
    [ObservableProperty] public partial string Factor { get; set; }
    [ObservableProperty] public partial string Unit { get; set; }
    [ObservableProperty] public partial string DailyGoal { get; set; }
    [ObservableProperty] public partial string InitialValue { get; set; }
    [ObservableProperty] public partial string MaintenanceHours { get; set; }

    /// <summary>Zerar e registrar manutenção agem sobre o modo já salvo, não sobre o que está sendo editado.</summary>
    public bool CanReset => _variable.Type == VariableType.Counter;
    public bool CanRegisterMaintenance => _variable is { Type: VariableType.HourMeter, Digital.MaintenanceHours: not null };

    [RelayCommand]
    private async Task SaveAsync()
    {
        var result = BoardConfigurationResult.NotNeeded;
        var ok = await RunAsync(async () =>
        {
            var reader = new FormReader();
            var settings = _variable.Digital! with { Mode = Mode, HistoryEnabled = HistoryEnabled, Invert = Invert };
            settings = Mode == DigitalMode.Counter
                ? settings with
                {
                    Edge = Edge,
                    Factor = reader.Number(nameof(Factor), Factor),
                    Unit = Unit.Trim(),
                    DailyGoal = reader.Optional(nameof(DailyGoal), DailyGoal),
                    InitialValue = reader.Optional(nameof(InitialValue), InitialValue) ?? 0
                }
                : settings with
                {
                    ActiveText = ActiveText.Trim(), InactiveText = InactiveText.Trim(), ActiveColor = ActiveColor, InactiveColor = InactiveColor,
                    MaintenanceHours = Mode == DigitalMode.HourMeter ? reader.Optional(nameof(MaintenanceHours), MaintenanceHours) : settings.MaintenanceHours
                };
            reader.ThrowIfInvalid();
            result = await _service.ConfigureAsync(_device.Id, _variable.Id, Name, IsEnabled, settings);
        });
        if (ok)
        {
            BoardMessages.Show(Shell, result, $"{_variable.Channel} configurada.");
            Shell.ClosePanel();
        }
        else if (Errors.Any)
        {
            Shell.Toast("Revise os campos destacados.", ToastKind.Error);
        }
    }

    [RelayCommand]
    private async Task ResetAsync()
    {
        if (!await Shell.ConfirmAsync(new("Zerar o contador?", $"O total de \"{_variable.Name}\" volta ao valor inicial. O histórico de produção já gravado é mantido.", "Zerar contador", true))) return;
        await RunAsync(() => _service.ResetCounterAsync(_variable), "Contador zerado.");
    }

    [RelayCommand]
    private async Task RegisterMaintenanceAsync()
    {
        if (!await Shell.ConfirmAsync(new("Registrar manutenção?", "A contagem até a próxima manutenção recomeça agora. As horas totais não mudam.", "Registrar"))) return;
        await RunAsync(() => _service.RegisterMaintenanceAsync(_variable), "Manutenção registrada.");
    }
}
