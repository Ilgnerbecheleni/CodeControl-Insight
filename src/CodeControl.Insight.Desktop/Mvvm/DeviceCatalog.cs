using CodeControl.Insight.Application.Devices;
using CodeControl.Insight.Application.History;
using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Desktop.Mvvm;

/// <summary>Cópia em memória dos cadastros para as telas. Os eventos chegam sempre na thread da interface.</summary>
public sealed class DeviceCatalog
{
    private readonly DeviceService _service;
    private readonly SynchronizationContext _ui = SynchronizationContext.Current ?? new SynchronizationContext();
    private Dictionary<int, ReportSource> _byVariable = [];

    public DeviceCatalog(DeviceService service)
    {
        _service = service;
        service.Changed += () => _ = ReloadAsync();
    }

    public IReadOnlyList<Device> Devices { get; private set; } = [];
    public IEnumerable<ReportSource> Variables => Devices.SelectMany(d => d.Variables.Select(v => new ReportSource(d, v)));
    public event Action? Changed;

    public ReportSource? Find(int variableId) => _byVariable.GetValueOrDefault(variableId);
    public Device? Find(Guid deviceId) => Devices.FirstOrDefault(d => d.Id == deviceId);

    public async Task ReloadAsync()
    {
        var devices = await Task.Run(() => _service.ListAsync()).ConfigureAwait(false);
        var done = new TaskCompletionSource();
        _ui.Post(_ =>
        {
            Devices = devices;
            _byVariable = Variables.ToDictionary(s => s.Variable.Id);
            Changed?.Invoke();
            done.SetResult();
        }, null);
        await done.Task.ConfigureAwait(false);
    }
}
