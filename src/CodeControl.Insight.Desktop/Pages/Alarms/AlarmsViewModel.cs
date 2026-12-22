using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Alarms;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages;

public enum AlarmTab
{
    Pending,
    History,
    Rules
}

public sealed record RuleLine(AlarmRule Rule, string Source, string Condition)
{
    public string Name => Rule.Name;
    public string Type => Options.AlarmType(Rule.Type);
    public string Priority => Options.Priority(Rule.Priority);
    public bool IsEnabled => Rule.IsEnabled;
}

public sealed partial class AlarmsViewModel(IShell shell, AlarmService service, DeviceCatalog catalog, ILiveData live, SessionService session, PanelFactory panels) : PageViewModel(shell)
{
    private const int PageSize = 100;
    private long _version = -1;

    public override string Title => "Alarmes";
    public override string Subtitle => "Avisos de operação dentro do aplicativo. Não use como proteção de segurança de máquinas ou pessoas.";
    public bool CanConfigure => session.Can(Permission.Configure);
    public bool CanAcknowledge => session.Can(Permission.AcknowledgeAlarms);

    public IReadOnlyList<Option<int>> Periods { get; } = [new(1, "Últimas 24 horas"), new(7, "Últimos 7 dias"), new(30, "Últimos 30 dias"), new(365, "Último ano")];

    [ObservableProperty] public partial AlarmTab Tab { get; set; }
    [ObservableProperty] public partial IReadOnlyList<AlarmLine> Pending { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<AlarmLine> Events { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<RuleLine> Rules { get; private set; } = [];
    [ObservableProperty] public partial int Days { get; set; } = 7;
    [ObservableProperty] public partial int PageIndex { get; private set; }
    [ObservableProperty] public partial bool HasNextPage { get; private set; }
    [ObservableProperty] public partial bool HasUnacknowledged { get; private set; }

    public bool HasPreviousPage => PageIndex > 0;
    public string PageText => $"Página {PageIndex + 1}";

    partial void OnPageIndexChanged(int value)
    {
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(PageText));
    }

    partial void OnDaysChanged(int value) => _ = LoadEventsAsync(0);

    partial void OnTabChanged(AlarmTab value) => _ = value switch
    {
        AlarmTab.History => LoadEventsAsync(0),
        AlarmTab.Rules => LoadRulesAsync(),
        _ => Task.CompletedTask
    };

    public override Task EnterAsync(object? argument)
    {
        OnTabChanged(Tab);
        return Task.CompletedTask;
    }

    public override void Tick(DateTime nowUtc)
    {
        if (live.AlarmVersion == _version) return;
        _version = live.AlarmVersion;
        Pending = [.. live.PendingAlarms.Where(a => a.IsPending).OrderByDescending(a => a.IsActive).ThenByDescending(a => a.Priority).ThenByDescending(a => a.ActivatedAtUtc).Select(a => new AlarmLine(a))];
        HasUnacknowledged = Pending.Any(p => p.CanAcknowledge);
    }

    private async Task LoadEventsAsync(int page)
    {
        IReadOnlyList<AlarmEvent> events = [];
        var from = DateTime.UtcNow.AddDays(-Days);
        if (!await RunAsync(async () => events = await service.QueryEventsAsync(from, DateTime.UtcNow, page * PageSize, PageSize))) return;
        (Events, PageIndex, HasNextPage) = ([.. events.Select(e => new AlarmLine(e))], page, events.Count == PageSize);
    }

    [RelayCommand] private Task NextPageAsync() => LoadEventsAsync(PageIndex + 1);
    [RelayCommand] private Task PreviousPageAsync() => LoadEventsAsync(PageIndex - 1);

    private async Task LoadRulesAsync()
    {
        IReadOnlyList<AlarmRule> rules = [];
        if (await RunAsync(async () => rules = await service.ListRulesAsync())) Rules = [.. rules.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).Select(Describe)];
    }

    private RuleLine Describe(AlarmRule rule)
    {
        var source = rule.VariableId is { } id ? catalog.Find(id) : null;
        var unit = source?.Variable.Unit ?? "";
        var condition = rule.Type switch
        {
            AlarmType.AboveLimit => $"Acima de {FormReader.Text(rule.Threshold)} {unit}",
            AlarmType.BelowLimit => $"Abaixo de {FormReader.Text(rule.Threshold)} {unit}",
            AlarmType.CounterAbove => $"Total acima de {FormReader.Text(rule.Threshold)} {unit}",
            AlarmType.NoUpdate => $"Sem dados por {FormReader.Text(rule.Threshold)} s",
            AlarmType.StateChange when source is not null => $"Quando ficar {Present.State(rule.TriggerState, source.Variable)}",
            AlarmType.GoalReached => $"Meta de {FormReader.Text(source?.Variable.Digital?.DailyGoal)} {unit}",
            AlarmType.Maintenance => $"A cada {FormReader.Text(source?.Variable.Digital?.MaintenanceHours)} h de uso",
            _ => "Quando perder a comunicação"
        };
        return new RuleLine(rule, source?.Label ?? catalog.Find(rule.DeviceId)?.Name ?? "", condition.TrimEnd());
    }

    [RelayCommand]
    private Task AcknowledgeAsync(AlarmLine line) => RunAsync(() => service.AcknowledgeAsync([line.Event]), "Alarme reconhecido.");

    [RelayCommand]
    private Task AcknowledgeAllAsync()
    {
        var events = Pending.Where(p => p.CanAcknowledge).Select(p => p.Event).ToList();
        return RunAsync(() => service.AcknowledgeAsync(events), "Alarmes reconhecidos.");
    }

    [RelayCommand] private void AddRule() => Shell.OpenPanel(panels.AlarmRule(null, () => _ = LoadRulesAsync()));
    [RelayCommand] private void EditRule(RuleLine line) => Shell.OpenPanel(panels.AlarmRule(line.Rule, () => _ = LoadRulesAsync()));

    [RelayCommand]
    private async Task ToggleRuleAsync(RuleLine line)
    {
        line.Rule.IsEnabled = !line.Rule.IsEnabled;
        await RunAsync(() => service.SaveRuleAsync(line.Rule), line.Rule.IsEnabled ? "Alarme ativado." : "Alarme desativado.");
        await LoadRulesAsync();
    }

    [RelayCommand]
    private async Task DeleteRuleAsync(RuleLine line)
    {
        if (!await Shell.ConfirmAsync(new("Excluir o alarme?", $"\"{line.Name}\" deixa de ser avaliado. As ocorrências já registradas são mantidas.", "Excluir", true))) return;
        await RunAsync(() => service.DeleteRuleAsync(line.Rule), "Alarme excluído.");
        await LoadRulesAsync();
    }
}
