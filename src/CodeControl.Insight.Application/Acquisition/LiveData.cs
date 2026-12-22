using System.Collections.Concurrent;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Alarms;

namespace CodeControl.Insight.Application.Acquisition;

/// <summary>
/// Últimos valores publicados pela aquisição. A interface consulta no próprio ritmo, então a frequência
/// das placas nunca dita a frequência de redesenho da tela.
/// </summary>
public interface ILiveData
{
    VariableSnapshot? Variable(int variableId);
    DeviceSnapshot Device(Guid deviceId);
    IReadOnlyList<AlarmEvent> PendingAlarms { get; }
    long AlarmVersion { get; }
    AcquisitionDiagnostics Diagnostics { get; }
}

public sealed record AcquisitionDiagnostics
{
    public long Received { get; init; }
    public long Discarded { get; init; }
    public int InboundQueue { get; init; }
    public int HistoryQueue { get; init; }
    public long HistoryWritten { get; init; }
    public long HistoryLost { get; init; }
    public string? DatabaseError { get; init; }
}

public sealed class LiveDataStore : ILiveData
{
    private readonly ConcurrentDictionary<int, VariableSnapshot> _variables = new();
    private readonly ConcurrentDictionary<Guid, DeviceSnapshot> _devices = new();
    private volatile IReadOnlyList<AlarmEvent> _alarms = [];
    private volatile AcquisitionDiagnostics _diagnostics = new();
    private long _alarmVersion;

    public VariableSnapshot? Variable(int variableId) => _variables.GetValueOrDefault(variableId);

    public DeviceSnapshot Device(Guid deviceId) =>
        _devices.GetValueOrDefault(deviceId) ?? new DeviceSnapshot(deviceId, DeviceConnectionState.NotPaired);

    public IReadOnlyList<AlarmEvent> PendingAlarms => _alarms;
    public long AlarmVersion => Interlocked.Read(ref _alarmVersion);
    public AcquisitionDiagnostics Diagnostics => _diagnostics;

    internal void Publish(VariableSnapshot snapshot) => _variables[snapshot.VariableId] = snapshot;
    internal void Publish(DeviceSnapshot snapshot) => _devices[snapshot.DeviceId] = snapshot;

    internal void Publish(IReadOnlyList<AlarmEvent> alarms)
    {
        _alarms = alarms;
        Interlocked.Increment(ref _alarmVersion);
    }

    internal void Update(Func<AcquisitionDiagnostics, AcquisitionDiagnostics> change)
    {
        lock (_devices) _diagnostics = change(_diagnostics);
    }

    internal void Retain(IReadOnlySet<int> variables, IReadOnlySet<Guid> devices)
    {
        foreach (var id in _variables.Keys.Where(k => !variables.Contains(k))) _variables.TryRemove(id, out _);
        foreach (var id in _devices.Keys.Where(k => !devices.Contains(k))) _devices.TryRemove(id, out _);
    }
}
