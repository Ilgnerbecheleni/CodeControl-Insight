using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Devices;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain.Devices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages.Panels;

/// <summary>Configuração de uma entrada 4–20 mA com prévia da conversão enquanto a pessoa digita.</summary>
public sealed partial class AnalogPanel : PanelViewModel
{
    private static readonly HashSet<string> PreviewFields =
        [nameof(Unit), nameof(ScaleMin), nameof(ScaleMax), nameof(InputMin), nameof(InputMax), nameof(Decimals), nameof(Quantity)];

    private readonly DeviceService _service;
    private readonly ILiveData _live;
    private readonly Device _device;
    private readonly Variable _variable;

    public AnalogPanel(IShell shell, DeviceService service, ILiveData live, Device device, Variable variable) : base(shell)
    {
        (_service, _live, _device, _variable) = (service, live, device, variable);
        var s = variable.Analog!;
        (Name, IsEnabled, Quantity, Unit, Decimals) = (variable.Name, variable.IsEnabled, s.Quantity, s.Unit, s.Decimals);
        (InputMin, InputMax, ScaleMin, ScaleMax) = (FormReader.Text(s.InputMin), FormReader.Text(s.InputMax), FormReader.Text(s.ScaleMin), FormReader.Text(s.ScaleMax));
        (HistoryEnabled, StorageMode, Interval, Deadband) = (s.HistoryEnabled, s.StorageMode, s.IntervalSeconds.ToString(), FormReader.Text(s.Deadband));
        (LowLimit, HighLimit) = (FormReader.Text(s.LowLimit), FormReader.Text(s.HighLimit));
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is { } name && PreviewFields.Contains(name)) UpdatePreview();
        };
        UpdatePreview();
    }

    public override string Title => $"Configurar {_variable.Channel}";
    public override string Subtitle => $"{_device.Name} · entrada analógica 4–20 mA";

    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial bool IsEnabled { get; set; }
    [ObservableProperty] public partial string Quantity { get; set; }
    [ObservableProperty] public partial string Unit { get; set; }
    [ObservableProperty] public partial int Decimals { get; set; }
    [ObservableProperty] public partial string InputMin { get; set; }
    [ObservableProperty] public partial string InputMax { get; set; }
    [ObservableProperty] public partial string ScaleMin { get; set; }
    [ObservableProperty] public partial string ScaleMax { get; set; }
    [ObservableProperty] public partial bool HistoryEnabled { get; set; }
    [ObservableProperty] public partial StorageMode StorageMode { get; set; }
    [ObservableProperty] public partial string Interval { get; set; }
    [ObservableProperty] public partial string Deadband { get; set; }
    [ObservableProperty] public partial string LowLimit { get; set; }
    [ObservableProperty] public partial string HighLimit { get; set; }

    [ObservableProperty] public partial string PreviewLow { get; private set; } = "";
    [ObservableProperty] public partial string PreviewMiddle { get; private set; } = "";
    [ObservableProperty] public partial string PreviewHigh { get; private set; } = "";
    [ObservableProperty] public partial string PreviewLowInput { get; private set; } = "";
    [ObservableProperty] public partial string PreviewMiddleInput { get; private set; } = "";
    [ObservableProperty] public partial string PreviewHighInput { get; private set; } = "";
    [ObservableProperty] public partial string PreviewNow { get; private set; } = "";

    public IReadOnlyList<string> Units => QuantityCatalog.Units.GetValueOrDefault(Quantity) ?? [];

    partial void OnQuantityChanged(string value)
    {
        OnPropertyChanged(nameof(Units));
        if (Units.Count > 0 && !Units.Contains(Unit)) Unit = Units[0];
    }

    public override void Tick(DateTime nowUtc) => UpdatePreview();

    private void UpdatePreview()
    {
        var reader = new FormReader();
        var settings = new AnalogSettings
        {
            InputMin = reader.Number("", InputMin), InputMax = reader.Number("", InputMax),
            ScaleMin = reader.Number("", ScaleMin), ScaleMax = reader.Number("", ScaleMax)
        };
        var valid = settings.InputMax > settings.InputMin;
        var middle = (settings.InputMin + settings.InputMax) / 2;
        (PreviewLowInput, PreviewMiddleInput, PreviewHighInput) = (Milliamps(settings.InputMin), Milliamps(middle), Milliamps(settings.InputMax));
        (PreviewLow, PreviewMiddle, PreviewHigh) = (Convert(settings.InputMin), Convert(middle), Convert(settings.InputMax));
        PreviewNow = _live.Variable(_variable.Id) is { IsCurrent: true, Raw: { } raw }
            ? $"Leitura atual: {Milliamps(raw)} = {Convert(raw)}"
            : "Sem leitura atual da placa para comparar.";

        string Milliamps(double value) => $"{Present.Number(value, 2)} mA";
        string Convert(double value) => valid ? $"{Present.Number(settings.Convert(value), Decimals)} {Unit}".Trim() : Present.NoValue;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var ok = await RunAsync(() =>
        {
            var reader = new FormReader();
            var settings = _variable.Analog! with
            {
                Quantity = Quantity,
                Unit = Unit.Trim(),
                Decimals = Decimals,
                InputMin = reader.Number(nameof(InputMin), InputMin),
                InputMax = reader.Number(nameof(InputMax), InputMax),
                ScaleMin = reader.Number(nameof(ScaleMin), ScaleMin),
                ScaleMax = reader.Number(nameof(ScaleMax), ScaleMax),
                HistoryEnabled = HistoryEnabled,
                StorageMode = StorageMode,
                IntervalSeconds = StorageMode == StorageMode.Interval ? reader.Integer("IntervalSeconds", Interval) : _variable.Analog!.IntervalSeconds,
                Deadband = StorageMode == StorageMode.Deadband ? reader.Number(nameof(Deadband), Deadband) : _variable.Analog!.Deadband,
                LowLimit = reader.Optional(nameof(LowLimit), LowLimit),
                HighLimit = reader.Optional(nameof(HighLimit), HighLimit)
            };
            reader.ThrowIfInvalid();
            return _service.ConfigureAsync(_device.Id, _variable.Id, Name, IsEnabled, settings);
        }, $"{_variable.Channel} configurada.");
        if (ok) Shell.ClosePanel();
        else if (Errors.Any) Shell.Toast("Revise os campos destacados.", ToastKind.Error);
    }
}
