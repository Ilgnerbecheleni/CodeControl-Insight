using System.Collections.ObjectModel;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain.Acquisition;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages;

public sealed partial class ShiftItem : ObservableObject
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Start { get; set; } = "";
}

public sealed partial class AcquisitionSection(IShell shell, ConfigurationService configuration) : SettingsSection(shell)
{
    [ObservableProperty] public partial string OfflineTimeout { get; set; } = "";
    public ObservableCollection<ShiftItem> Shifts { get; } = [];

    public override Task LoadAsync()
    {
        var value = configuration.Get<AcquisitionSettings>();
        OfflineTimeout = value.OfflineTimeoutSeconds.ToString();
        Shifts.Clear();
        foreach (var shift in value.Shifts.OrderBy(s => s.Start)) Shifts.Add(new ShiftItem { Name = shift.Name, Start = shift.Start.ToString("HH:mm") });
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void AddShift() => Shifts.Add(new ShiftItem { Name = $"{Shifts.Count + 1}º turno", Start = "00:00" });

    [RelayCommand]
    private void RemoveShift(ShiftItem item) => Shifts.Remove(item);

    [RelayCommand]
    private Task SaveAsync()
    {
        var items = Shifts.ToList();
        return RunAsync(() =>
        {
            var reader = new FormReader();
            var timeout = reader.Integer("OfflineTimeoutSeconds", OfflineTimeout);
            var shifts = new List<Shift>();
            foreach (var item in items)
            {
                if (TimeOnly.TryParseExact(item.Start.Trim(), ["H:mm", "HH:mm"], out var start)) shifts.Add(new(item.Name.Trim(), start));
                else reader.Add("Shifts", "Informe os horários como 06:00.");
            }
            reader.ThrowIfInvalid();
            return configuration.SaveAcquisitionAsync(configuration.Get<AcquisitionSettings>() with { OfflineTimeoutSeconds = timeout, Shifts = shifts });
        }, "Aquisição atualizada.");
    }
}
