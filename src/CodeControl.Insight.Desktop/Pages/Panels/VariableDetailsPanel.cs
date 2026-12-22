using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.History;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Desktop.Theme;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages.Panels;

public sealed record Fact(string Label, string Value);

/// <summary>Detalhes de uma variável com o gráfico da última hora.</summary>
public sealed partial class VariableDetailsPanel(IShell shell, ILiveData live, HistoryService history, SessionService session, PanelFactory panels, Device device, Variable variable) : PanelViewModel(shell)
{
    private DateTime _nextChart;

    public override string Title => variable.Name;
    public override string Subtitle => $"{device.Name} · {device.Location} · {variable.Channel}";
    public override double Width => 520;
    public bool CanConfigure => session.Can(Permission.Configure);
    public VariableItem Item { get; } = new(device, variable);

    [ObservableProperty] public partial IReadOnlyList<Fact> Facts { get; private set; } = [];
    [ObservableProperty] public partial ChartModel? Chart { get; private set; }
    [ObservableProperty] public partial bool HasChart { get; private set; }
    [ObservableProperty] public partial string ChartTitle { get; private set; } = "Última hora";
    [ObservableProperty] public partial string ChartMessage { get; private set; } = "Carregando…";

    public override void Tick(DateTime nowUtc)
    {
        Item.Update(live, nowUtc);
        Facts = [.. BuildFacts()];
        if (nowUtc < _nextChart) return;
        _nextChart = nowUtc.AddSeconds(10);
        _ = LoadChartAsync(nowUtc);
    }

    private IEnumerable<Fact> BuildFacts()
    {
        var s = Item.Snapshot;
        yield return new("Sinal da placa", Item.RawText.Length > 0 ? Item.RawText : Present.NoValue);
        yield return new("Qualidade", Item.QualityText);
        yield return new("Horário da leitura", Present.DateTimeText(s?.SourceUtc));
        yield return new("Recebida em", Present.DateTimeText(s?.ReceivedUtc));
        if (variable.Analog is { } analog)
        {
            yield return new("Escala", $"{Present.Number(analog.ScaleMin, analog.Decimals)} a {Present.Quantity(analog.ScaleMax, variable)}");
            yield return new("Limites", $"{Present.Quantity(analog.LowLimit, variable)} / {Present.Quantity(analog.HighLimit, variable)}");
        }
        if (s?.Counter is { } c)
        {
            yield return new("Hoje", Present.Quantity(c.Today, variable));
            yield return new(c.ShiftName, Present.Quantity(c.Shift, variable));
            yield return new("Este mês", Present.Quantity(c.Month, variable));
            yield return new("Última hora", Present.Quantity(c.LastHour, variable));
            yield return new("Meta do dia", Present.Quantity(c.DailyGoal, variable));
            yield return new("Tempo médio entre pulsos", Present.Duration(c.AverageBetweenEvents));
        }
        if (s?.HourMeter is { } h)
        {
            yield return new("Ligado hoje", Present.Hours(h.TodayOn));
            yield return new("Total ligado", Present.Hours(h.TotalOn));
            yield return new("Total desligado", Present.Hours(h.TotalOff));
            yield return new("Partidas", h.Starts.ToString("N0"));
            yield return new("Última operação", Present.Duration(h.LastOperation));
            yield return new("Operação média", Present.Duration(h.AverageOperation));
            if (h.HoursToMaintenance is { } left) yield return new("Próxima manutenção", left > 0 ? $"em {Present.Number(left, 1)} h de uso" : $"vencida há {Present.Number(-left, 1)} h de uso");
        }
    }

    private async Task LoadChartAsync(DateTime nowUtc)
    {
        try
        {
            if (variable.Type is VariableType.Counter or VariableType.HourMeter)
            {
                ChartTitle = "Hoje, por hora";
                var points = await Task.Run(() => history.GetPeriodsAsync(variable, DateTime.Today.ToUniversalTime(), nowUtc, PeriodGrouping.Hour));
                HasChart = points.Count > 0;
                if (HasChart) Chart = ChartFactory.Columns([(variable.Name, ChartTheme.SeriesColors[0], variable, points)]);
            }
            else
            {
                var from = nowUtc.AddHours(-1);
                var series = await Task.Run(() => history.GetSeriesAsync(variable, from, nowUtc));
                HasChart = series.Points.Any(p => p.Value is not null);
                if (HasChart) Chart = ChartFactory.Trend([new(variable.Name, ChartTheme.SeriesColors[0], series)], from, nowUtc);
            }
            ChartMessage = variable.Analog?.HistoryEnabled == false || variable.Digital?.HistoryEnabled == false
                ? "O histórico desta variável está desligado."
                : "Ainda não há histórico neste período.";
        }
        catch (Exception ex)
        {
            _nextChart = DateTime.MaxValue;
            Shell.Report(ex);
        }
    }

    [RelayCommand]
    private void Configure() => Shell.OpenPanel(panels.ConfigureVariable(device, variable));

    [RelayCommand]
    private void OpenHistory() => Shell.Navigate("history", variable.Id);
}
