using System.Globalization;
using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Desktop.Controls;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Devices;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CodeControl.Insight.Desktop.Mvvm;

/// <summary>Regras de apresentação de valores, iguais em todas as telas.</summary>
public static class Present
{
    public const string NoValue = "—";
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("pt-BR");

    public static string Number(double value, int decimals) => value.ToString("N" + decimals, Culture);

    public static int Decimals(Variable variable) => variable.Type switch
    {
        VariableType.Analog => variable.Analog!.Decimals,
        VariableType.Counter => variable.Digital!.Factor % 1 == 0 ? 0 : 2,
        VariableType.HourMeter => 1,
        _ => 0
    };

    public static string Quantity(double? value, Variable variable) =>
        value is { } v ? $"{Number(v, Decimals(variable))} {variable.Unit}".Trim() : NoValue;

    public static string State(bool state, Variable variable) => state ? variable.Digital!.ActiveText : variable.Digital!.InactiveText;

    public static string Hours(TimeSpan? time) => time is { } t ? $"{(long)t.TotalHours} h {t.Minutes:00} min" : NoValue;

    public static string Duration(TimeSpan? time) => time switch
    {
        null => NoValue,
        { TotalSeconds: < 60 } t => $"{t.TotalSeconds.ToString("0.#", Culture)} s",
        { TotalMinutes: < 60 } t => $"{t.Minutes} min {t.Seconds:00} s",
        { } t => Hours(t)
    };

    public static string Ago(DateTime? utc, DateTime nowUtc)
    {
        if (utc is not { } time) return "Nunca";
        var age = nowUtc - time;
        return age.TotalSeconds switch
        {
            < 3 => "Agora",
            < 60 => $"Há {(int)age.TotalSeconds} s",
            < 3600 => $"Há {(int)age.TotalMinutes} min",
            < 86400 => $"Há {(int)age.TotalHours} h",
            _ => time.ToLocalTime().ToString("dd/MM/yyyy HH:mm", Culture)
        };
    }

    public static string DateTimeText(DateTime? utc) => utc?.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", Culture) ?? NoValue;

    public static string Quality(DataQuality quality) => quality.ToDisplay();

    public static string TypeName(VariableType type) => type switch
    {
        VariableType.Analog => "Analógica",
        VariableType.Discrete => "Discreta",
        VariableType.Counter => "Contador",
        _ => "Horímetro"
    };

    public static (string Text, StatusKind Kind) Device(DeviceConnectionState state) => state switch
    {
        DeviceConnectionState.Online => ("Online", StatusKind.Good),
        DeviceConnectionState.Offline => ("Offline", StatusKind.Danger),
        DeviceConnectionState.WaitingData => ("Aguardando dados", StatusKind.Warning),
        _ => ("Sem placa", StatusKind.Neutral)
    };
}

/// <summary>Variável com valor ao vivo para tabelas, cards e detalhes.</summary>
public sealed partial class VariableItem(Device device, Variable variable) : ObservableObject
{
    public Device Device { get; private set; } = device;
    public Variable Variable { get; private set; } = variable;
    public int Id => Variable.Id;
    public string Name => Variable.Name;
    public string Channel => Variable.Channel;
    public string DeviceName => Device.Name;
    public string Location => Device.Location;
    public string TypeName => Present.TypeName(Variable.Type);
    public string Quantity => Variable.Analog?.Quantity ?? TypeName;
    public bool IsEnabled => Variable.IsEnabled;
    public bool IsFavorite => Variable.IsFavorite;
    public VariableSnapshot? Snapshot { get; private set; }

    [ObservableProperty] public partial string ValueText { get; private set; } = Present.NoValue;
    [ObservableProperty] public partial string UnitText { get; private set; } = "";

    /// <summary>Preenchido somente quando não há leitura atual, para nunca confundir o último valor com o presente.</summary>
    [ObservableProperty] public partial string LastKnownText { get; private set; } = "";
    [ObservableProperty] public partial string StatusText { get; private set; } = "";
    [ObservableProperty] public partial StatusKind Status { get; private set; }
    [ObservableProperty] public partial string QualityText { get; private set; } = "";
    [ObservableProperty] public partial string UpdatedText { get; private set; } = "";
    [ObservableProperty] public partial string RawText { get; private set; } = "";
    [ObservableProperty] public partial string DetailText { get; private set; } = "";
    [ObservableProperty] public partial bool IsInAlarm { get; private set; }
    [ObservableProperty] public partial string? StateColor { get; private set; }

    public void Rebind(Device device, Variable variable)
    {
        (Device, Variable) = (device, variable);
        OnPropertyChanged(string.Empty);
    }

    public void Update(ILiveData live, DateTime nowUtc)
    {
        var snapshot = Snapshot = live.Variable(Id);
        var state = live.Device(Device.Id).State;
        IsInAlarm = live.PendingAlarms.Any(a => a.IsActive && a.VariableId == Id);
        UpdatedText = Present.Ago(snapshot?.ReceivedUtc, nowUtc);

        if (!IsEnabled || snapshot is null || snapshot.Quality == DataQuality.NoData)
        {
            (ValueText, UnitText, LastKnownText, RawText, DetailText, StateColor) = (Present.NoValue, "", "", "", "", null);
            QualityText = Present.Quality(DataQuality.NoData);
            (StatusText, Status) = !IsEnabled ? ("Desativada", StatusKind.Neutral) : state == DeviceConnectionState.Online ? ("Sem dados", StatusKind.Warning) : Present.Device(state);
            return;
        }

        var text = Format(snapshot);
        ValueText = snapshot.IsCurrent ? text : Present.NoValue;
        UnitText = snapshot.IsCurrent ? Variable.Unit : "";
        LastKnownText = snapshot.IsCurrent ? "" : $"Último valor: {text} {Variable.Unit}".TrimEnd();
        QualityText = Present.Quality(snapshot.Quality);
        StateColor = snapshot is { IsCurrent: true, State: { } on } && Variable.Type is VariableType.Discrete or VariableType.HourMeter
            ? on ? Variable.Digital!.ActiveColor : Variable.Digital!.InactiveColor
            : null;
        RawText = Variable.Type switch
        {
            VariableType.Analog => snapshot.Raw is { } ma ? $"{Present.Number(ma, 2)} mA" : Present.NoValue,
            VariableType.Counter => snapshot.Raw is { } pulses ? $"{Present.Number(pulses, 0)} pulsos" : Present.NoValue,
            VariableType.HourMeter => snapshot.Raw is { } seconds ? $"{Present.Number(seconds, 0)} s" : Present.NoValue,
            _ => snapshot.Raw is { } level ? level > 0 ? "Acionada" : "Desacionada" : Present.NoValue
        };
        DetailText = snapshot switch
        {
            { Counter: { } c } => $"Hoje: {Present.Quantity(c.Today, Variable)}",
            { HourMeter: { } h } => $"Hoje: {Present.Hours(h.TodayOn)}",
            _ => ""
        };
        (StatusText, Status) = snapshot.Quality switch
        {
            DataQuality.Offline => ("Offline", StatusKind.Danger),
            DataQuality.UnderRange or DataQuality.OverRange or DataQuality.Invalid => (QualityText, StatusKind.Warning),
            _ when IsInAlarm => ("Em alarme", StatusKind.Danger),
            DataQuality.Late or DataQuality.ClockUncertain => (QualityText, StatusKind.Warning),
            _ => ("Normal", StatusKind.Good)
        };
    }

    private string Format(VariableSnapshot snapshot) => Variable.Type == VariableType.Discrete
        ? snapshot.State is { } on ? Present.State(on, Variable) : Present.NoValue
        : snapshot.Value is { } value ? Present.Number(value, Present.Decimals(Variable)) : Present.NoValue;
}
