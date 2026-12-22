using System.Globalization;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;
using Microsoft.Extensions.Logging;

namespace CodeControl.Insight.Application.Acquisition;

/// <summary>Mantém as regras ativas e os alarmes pendentes. Só é chamado pelo laço de aquisição, por isso não usa travas.</summary>
internal sealed class AlarmEngine(
    IAlarmRepository repository,
    IEnumerable<IAlarmNotificationChannel> channels,
    LiveDataStore live,
    ILogger logger)
{
    private readonly Dictionary<int, AlarmEvaluator> _evaluators = [];
    private readonly HashSet<AlarmEvent> _unsaved = [];
    private List<AlarmEvent> _pending = [];

    public async Task LoadAsync(DateTime nowUtc, IReadOnlyDictionary<Guid, DeviceRuntime> devices, CancellationToken ct)
    {
        if (_evaluators.Count == 0 && _pending.Count == 0)
            _pending = [.. await repository.ListPendingEventsAsync(ct)];

        var rules = (await repository.ListRulesAsync(ct)).Where(r => r.IsEnabled && devices.ContainsKey(r.DeviceId)).ToDictionary(r => r.Id);
        foreach (var alarm in _pending.Where(a => a.IsActive && !(a.RuleId is { } id && rules.ContainsKey(id))).ToList())
        {
            alarm.NormalizedAtUtc = nowUtc;
            _unsaved.Add(alarm);
        }

        _evaluators.Clear();
        foreach (var rule in rules.Values)
            _evaluators[rule.Id] = new AlarmEvaluator(rule, _pending.Any(a => a.IsActive && a.RuleId == rule.Id));
        _pending.RemoveAll(a => !devices.ContainsKey(a.DeviceId));
        Publish();
    }

    public void Evaluate(IReadOnlyDictionary<Guid, DeviceRuntime> devices, DateTime nowUtc)
    {
        var changed = false;
        foreach (var evaluator in _evaluators.Values)
        {
            var rule = evaluator.Rule;
            if (!devices.TryGetValue(rule.DeviceId, out var device)) continue;
            var variable = rule.VariableId is { } id ? device.Variables.GetValueOrDefault(id) : null;
            if (rule.NeedsVariable && variable is not { Variable.IsEnabled: true }) continue;

            switch (evaluator.Evaluate(variable?.Snapshot, device.Snapshot, nowUtc))
            {
                case AlarmTransition.Activated:
                    var alarm = Create(rule, device.Device, variable, nowUtc);
                    _pending.Insert(0, alarm);
                    _unsaved.Add(alarm);
                    changed = true;
                    _ = NotifyAsync(alarm);
                    break;
                case AlarmTransition.Normalized:
                    foreach (var active in _pending.Where(a => a.IsActive && a.RuleId == rule.Id))
                    {
                        active.NormalizedAtUtc = nowUtc;
                        _unsaved.Add(active);
                        changed = true;
                    }
                    break;
            }
        }
        if (changed) Publish();
    }

    public void Acknowledge(IReadOnlySet<long> ids, string user, DateTime nowUtc)
    {
        foreach (var alarm in _pending.Where(a => a.AcknowledgedAtUtc is null && ids.Contains(a.Id)))
        {
            alarm.AcknowledgedAtUtc = nowUtc;
            alarm.AcknowledgedBy = user;
            _unsaved.Add(alarm);
        }
        Publish();
    }

    /// <summary>Grava as mudanças pendentes. Se o banco falhar, elas continuam na lista para a próxima tentativa.</summary>
    public async Task SaveAsync(CancellationToken ct)
    {
        if (_unsaved.Count == 0) return;
        foreach (var alarm in _unsaved.ToList())
        {
            try
            {
                await repository.SaveEventAsync(alarm, ct);
                _unsaved.Remove(alarm);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Falha ao gravar o alarme {Alarm}; nova tentativa em seguida", alarm.Name);
                break;
            }
        }
        _pending.RemoveAll(a => !a.IsPending && !_unsaved.Contains(a));
        Publish();
    }

    private async Task NotifyAsync(AlarmEvent alarm)
    {
        foreach (var channel in channels)
        {
            try
            {
                await channel.NotifyAsync(alarm, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha ao notificar o alarme {Alarm}", alarm.Name);
            }
        }
    }

    // Cópia para que a interface não veja o objeto sendo alterado pelo laço de aquisição.
    private void Publish() => live.Publish([.. _pending.Select(a => a.Copy())]);

    private static AlarmEvent Create(AlarmRule rule, Device device, VariableRuntime? variable, DateTime nowUtc) => new()
    {
        RuleId = rule.Id,
        Name = rule.Name,
        Type = rule.Type,
        Priority = rule.Priority,
        DeviceId = device.Id,
        VariableId = rule.VariableId,
        Source = variable is null ? device.Name : $"{device.Name} · {variable.Variable.Name}",
        Detail = Describe(rule, variable),
        ActivatedAtUtc = nowUtc
    };

    private static string Describe(AlarmRule rule, VariableRuntime? runtime)
    {
        var snapshot = runtime?.Snapshot;
        var variable = runtime?.Variable;
        var unit = variable?.Unit;
        string Number(double? x) => $"{x?.ToString("N" + (variable?.Analog?.Decimals ?? 0), CultureInfo.CurrentCulture)} {unit}".Trim();
        return rule.Type switch
        {
            AlarmType.AboveLimit => $"Valor {Number(snapshot?.Value)} acima do limite de {Number(rule.Threshold)}",
            AlarmType.BelowLimit => $"Valor {Number(snapshot?.Value)} abaixo do limite de {Number(rule.Threshold)}",
            AlarmType.StateChange => $"Mudou para {(rule.TriggerState ? variable?.Digital?.ActiveText : variable?.Digital?.InactiveText)}",
            AlarmType.DeviceOffline => "Dispositivo sem comunicação",
            AlarmType.NoUpdate => $"Sem atualização há mais de {rule.Threshold:N0} s",
            AlarmType.GoalReached => $"Meta diária de {Number(snapshot?.Counter?.DailyGoal)} atingida",
            AlarmType.CounterAbove => $"Contador em {Number(snapshot?.Counter?.Total)}, acima de {Number(rule.Threshold)}",
            _ => "Intervalo de manutenção atingido"
        };
    }
}
