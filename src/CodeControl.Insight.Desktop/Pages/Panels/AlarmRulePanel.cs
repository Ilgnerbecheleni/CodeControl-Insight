using CodeControl.Insight.Application.Alarms;
using CodeControl.Insight.Application.History;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages.Panels;

/// <summary>Regra a editar (nula cria uma nova) e o que fazer quando o painel fechar.</summary>
public sealed record AlarmRuleTarget(AlarmRule? Rule, Action Closed);

public sealed partial class AlarmRulePanel : PanelViewModel
{
    private readonly AlarmService _service;
    private readonly DeviceCatalog _catalog;
    private readonly AlarmRuleTarget _target;

    public AlarmRulePanel(IShell shell, AlarmService service, DeviceCatalog catalog, AlarmRuleTarget target) : base(shell)
    {
        (_service, _catalog, _target) = (service, catalog, target);
        var rule = target.Rule ?? new AlarmRule();
        Type = rule.Type;
        (Name, Priority, IsEnabled, TriggerState) = (rule.Name, rule.Priority, rule.IsEnabled, rule.TriggerState);
        (Threshold, Hysteresis) = (FormReader.Text(rule.Threshold), FormReader.Text(rule.Hysteresis));
        (ActivationDelay, NormalizationDelay) = (rule.ActivationDelaySeconds.ToString(), rule.NormalizationDelaySeconds.ToString());
        Variable = Variables.FirstOrDefault(v => v.Variable.Id == rule.VariableId);
        Device = Devices.FirstOrDefault(d => d.Id == rule.DeviceId);
    }

    public bool IsNew => _target.Rule is null;
    public override string Title => IsNew ? "Novo alarme" : "Editar alarme";
    public bool IsFromLimits => _target.Rule?.IsFromVariableLimits == true;
    public bool CanChangeSource => !IsFromLimits;

    [ObservableProperty] public partial AlarmType Type { get; set; }
    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial AlarmPriority Priority { get; set; }
    [ObservableProperty] public partial bool IsEnabled { get; set; }
    [ObservableProperty] public partial bool TriggerState { get; set; }
    [ObservableProperty] public partial string Threshold { get; set; }
    [ObservableProperty] public partial string Hysteresis { get; set; }
    [ObservableProperty] public partial string ActivationDelay { get; set; }
    [ObservableProperty] public partial string NormalizationDelay { get; set; }
    [ObservableProperty] public partial ReportSource? Variable { get; set; }
    [ObservableProperty] public partial Device? Device { get; set; }

    public IReadOnlyList<Device> Devices => _catalog.Devices;
    public IReadOnlyList<ReportSource> Variables => [.. _catalog.Variables.Where(v => AlarmRule.Accepts(Type, v.Variable.Type) && v.Variable.IsEnabled)];
    public bool NeedsVariable => Type != AlarmType.DeviceOffline;
    public bool HasVariables => Variables.Count > 0;
    public bool NeedsThreshold => Type is AlarmType.AboveLimit or AlarmType.BelowLimit or AlarmType.CounterAbove or AlarmType.NoUpdate;
    public bool UsesHysteresis => Type is AlarmType.AboveLimit or AlarmType.BelowLimit;
    public bool UsesState => Type == AlarmType.StateChange && Variable is not null;
    public string ThresholdLabel => Type == AlarmType.NoUpdate ? "Tempo sem dados, em segundos" : $"Limite{(Variable is { Variable.Unit.Length: > 0 } v ? $", em {v.Variable.Unit}" : "")}";
    public string ActiveText => Variable?.Variable.Digital?.ActiveText ?? "";
    public string InactiveText => Variable?.Variable.Digital?.InactiveText ?? "";

    partial void OnTypeChanged(AlarmType value)
    {
        OnPropertyChanged(string.Empty);
        if (Variable is not null && !AlarmRule.Accepts(value, Variable.Variable.Type)) Variable = null;
    }

    partial void OnVariableChanged(ReportSource? value)
    {
        foreach (var name in (string[])[nameof(ThresholdLabel), nameof(UsesState), nameof(ActiveText), nameof(InactiveText)]) OnPropertyChanged(name);
        SuggestName();
    }

    partial void OnDeviceChanged(Device? value) => SuggestName();

    private void SuggestName()
    {
        if (!IsNew || (Name.Length > 0 && Name != _suggested)) return;
        var source = NeedsVariable ? Variable?.Variable.Name : Device?.Name;
        if (source is not null) Name = _suggested = $"{source}: {Options.AlarmType(Type).ToLower()}";
    }

    private string _suggested = "";

    [RelayCommand]
    private async Task SaveAsync()
    {
        var ok = await RunAsync(() =>
        {
            var reader = new FormReader();
            var threshold = NeedsThreshold ? reader.Number("Threshold", Threshold) : (double?)null;
            var hysteresis = UsesHysteresis ? reader.Optional("Hysteresis", Hysteresis) ?? 0 : 0;
            var activation = reader.Integer("ActivationDelaySeconds", ActivationDelay);
            var normalization = reader.Integer("NormalizationDelaySeconds", NormalizationDelay);
            if (!NeedsVariable && Device is null) reader.Add("DeviceId", "Escolha o dispositivo.");
            reader.ThrowIfInvalid();

            var rule = _target.Rule ?? new AlarmRule();
            (rule.Name, rule.Type, rule.Priority, rule.IsEnabled, rule.TriggerState) = (Name, Type, Priority, IsEnabled, TriggerState);
            (rule.Threshold, rule.Hysteresis, rule.ActivationDelaySeconds, rule.NormalizationDelaySeconds) = (threshold, hysteresis, activation, normalization);
            (rule.VariableId, rule.DeviceId) = NeedsVariable ? (Variable?.Variable.Id, Variable?.Device.Id ?? Guid.Empty) : (null, Device!.Id);
            return _service.SaveRuleAsync(rule);
        }, "Alarme salvo.");
        if (ok) Shell.ClosePanel();
    }

    public override void Closed() => _target.Closed();
}
