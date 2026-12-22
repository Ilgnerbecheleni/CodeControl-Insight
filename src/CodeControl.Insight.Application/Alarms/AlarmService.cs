using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.Security;

namespace CodeControl.Insight.Application.Alarms;

public sealed class AlarmService(IAlarmRepository alarms, IDeviceRepository devices, AcquisitionEngine engine, ISession session, IAuditLog audit)
{
    public Task<IReadOnlyList<AlarmRule>> ListRulesAsync(CancellationToken ct = default) => alarms.ListRulesAsync(ct);

    public Task<IReadOnlyList<AlarmEvent>> QueryEventsAsync(DateTime fromUtc, DateTime toUtc, int skip, int take, CancellationToken ct = default) =>
        alarms.QueryEventsAsync(fromUtc, toUtc, skip, take, ct);

    public async Task SaveRuleAsync(AlarmRule rule, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        Variable? variable = null;
        if (rule.NeedsVariable)
        {
            variable = (await devices.ListAsync(ct)).SelectMany(d => d.Variables).FirstOrDefault(v => v.Id == rule.VariableId);
            if (variable is not null) rule.DeviceId = variable.DeviceId;
        }
        else
        {
            rule.VariableId = null;
        }

        rule.Validate(variable);
        await alarms.SaveRuleAsync(rule, ct);
        await audit.WriteAsync("Alarme configurado", rule.Name, ct);
        await engine.ReloadAsync();
    }

    public async Task DeleteRuleAsync(AlarmRule rule, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        await alarms.DeleteRuleAsync(rule.Id, ct);
        await audit.WriteAsync("Alarme excluído", rule.Name, ct);
        await engine.ReloadAsync();
    }

    public async Task AcknowledgeAsync(IReadOnlyCollection<AlarmEvent> events, CancellationToken ct = default)
    {
        session.Require(Permission.AcknowledgeAlarms);
        if (events.Count == 0) return;
        await engine.AcknowledgeAsync(events.Select(e => e.Id).ToHashSet(), session.Current!.DisplayName);
        await audit.WriteAsync("Alarme reconhecido", string.Join(", ", events.Select(e => e.Name).Distinct()), ct);
    }
}
