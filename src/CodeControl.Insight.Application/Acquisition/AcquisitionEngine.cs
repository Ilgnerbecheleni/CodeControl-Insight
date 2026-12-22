using System.Threading.Channels;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.History;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeControl.Insight.Application.Acquisition;

/// <summary>
/// Núcleo de aquisição. Todas as mensagens passam por uma fila e um único laço as processa, então o
/// estado interno não precisa de travas. Não depende da interface: pode rodar em um serviço do Windows.
/// </summary>
public sealed class AcquisitionEngine : BackgroundService, IFrameSink
{
    private const int InboundCapacity = 5_000;
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan StateInterval = TimeSpan.FromSeconds(5);

    private readonly Channel<object> _inbox = Channel.CreateBounded<object>(new BoundedChannelOptions(InboundCapacity)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait
    });

    private readonly IDeviceRepository _devices;
    private readonly IHistoryStore _store;
    private readonly HistoryQueue _history;
    private readonly ISettingsStore _settings;
    private readonly LiveDataStore _live;
    private readonly TimeProvider _clock;
    private readonly ILogger<AcquisitionEngine> _logger;
    private readonly AlarmEngine _alarms;

    private readonly Dictionary<Guid, DeviceRuntime> _byId = [];
    private readonly Dictionary<string, DeviceRuntime> _byHardware = new(StringComparer.Ordinal);
    private HistoryCollector _collector = new();
    private DateTime _lastStateFlush;

    private sealed record Tick;
    private sealed record Work(Func<CancellationToken, Task> Run, TaskCompletionSource Done);

    public AcquisitionEngine(
        IDeviceRepository devices, IHistoryStore store, HistoryQueue history, IAlarmRepository alarms,
        IEnumerable<IAlarmNotificationChannel> channels, ISettingsStore settings, LiveDataStore live,
        TimeProvider clock, ILogger<AcquisitionEngine> logger)
    {
        (_devices, _store, _history, _settings, _live, _clock, _logger) = (devices, store, history, settings, live, clock, logger);
        _alarms = new AlarmEngine(alarms, channels, live, logger);
    }

    private DateTime UtcNow => _clock.GetUtcNow().UtcDateTime;

    public ValueTask PostAsync(DeviceFrame frame, CancellationToken cancellationToken = default) => _inbox.Writer.WriteAsync(frame, cancellationToken);

    /// <summary>Recarrega dispositivos e alarmes depois de uma alteração no cadastro.</summary>
    public Task ReloadAsync() => RunAsync(LoadAsync);

    public Task ResetCounterAsync(int variableId) => RunOnDigital(variableId, r => r.State.ResetCounter(UtcNow));

    public Task RegisterMaintenanceAsync(int variableId) => RunOnDigital(variableId, r => r.State.RegisterMaintenance());

    public Task AcknowledgeAsync(IReadOnlySet<long> eventIds, string user) => RunAsync(async ct =>
    {
        _alarms.Acknowledge(eventIds, user, UtcNow);
        await _alarms.SaveAsync(ct);
    });

    private Task RunOnDigital(int variableId, Action<DigitalRuntime> action) => RunAsync(_ =>
    {
        var runtime = _byId.Values.Select(d => d.Variables.GetValueOrDefault(variableId)).OfType<DigitalRuntime>().FirstOrDefault()
            ?? throw new InvalidOperationException($"Variável {variableId} não encontrada na aquisição.");
        action(runtime);
        runtime.MarkStateDirty();
        runtime.Refresh(UtcNow, _settings.Get<AcquisitionSettings>());
        _live.Publish(runtime.Snapshot);
        FlushHistory(includeState: true);
        return Task.CompletedTask;
    });

    /// <summary>Executa uma ação dentro do laço de aquisição e aguarda o término.</summary>
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        var work = new Work(action, new(TaskCreationOptions.RunContinuationsAsynchronously));
        await _inbox.Writer.WriteAsync(work);
        await work.Done.Task;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await LoadUntilReadyAsync(stoppingToken);
        using var timer = _clock.CreateTimer(_ => _inbox.Writer.TryWrite(new Tick()), null, TickInterval, TickInterval);
        try
        {
            await foreach (var message in _inbox.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await HandleAsync(message, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Uma mensagem problemática não pode derrubar a aquisição das demais placas.
                    _logger.LogError(ex, "Falha ao processar {Message}", message.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            // Encerramento: marca a interrupção no histórico e entrega os acumuladores para gravação.
            foreach (var device in _byId.Values) device.GoOffline(UtcNow, _collector);
            FlushHistory(includeState: true);
            _history.Complete();
            _inbox.Writer.TryComplete();
            while (_inbox.Reader.TryRead(out var left))
                if (left is Work work) work.Done.TrySetCanceled(CancellationToken.None);
        }
    }

    private async Task LoadUntilReadyAsync(CancellationToken ct)
    {
        while (true)
        {
            try
            {
                await LoadAsync(ct);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Falha ao carregar os dispositivos; nova tentativa em 5 s");
                await Task.Delay(TimeSpan.FromSeconds(5), _clock, ct);
            }
        }
    }

    private async Task HandleAsync(object message, CancellationToken ct)
    {
        switch (message)
        {
            case TelemetryFrame frame:
                OnTelemetry(frame);
                break;
            case StatusFrame { Online: false } status when _byHardware.TryGetValue(status.HardwareId, out var device):
                device.GoOffline(UtcNow, _collector);
                Publish(device);
                break;
            case Tick:
                await OnTickAsync(ct);
                break;
            case Work work:
                try
                {
                    await work.Run(ct);
                    work.Done.TrySetResult();
                }
                catch (Exception ex)
                {
                    work.Done.TrySetException(ex);
                }
                break;
        }
    }

    private void OnTelemetry(TelemetryFrame frame)
    {
        var accepted = _byHardware.TryGetValue(frame.HardwareId, out var device)
            && device.Process(frame, _settings.Get<AcquisitionSettings>(), _collector);
        _live.Update(d => accepted ? d with { Received = d.Received + 1 } : d with { Discarded = d.Discarded + 1 });
        if (device is null) return;
        Publish(device);
        // Avaliar a cada mensagem evita perder alarmes de curta duração entre dois ciclos do relógio.
        if (accepted) _alarms.Evaluate(_byId, UtcNow);
    }

    private async Task OnTickAsync(CancellationToken ct)
    {
        var now = UtcNow;
        var settings = _settings.Get<AcquisitionSettings>();
        foreach (var device in _byId.Values)
        {
            device.CheckTimeout(now, settings, _collector);
            foreach (var variable in device.Variables.Values) variable.Refresh(now, settings);
            Publish(device);
        }
        _alarms.Evaluate(_byId, now);
        await _alarms.SaveAsync(ct);

        var includeState = now - _lastStateFlush >= StateInterval;
        FlushHistory(includeState);
        if (includeState) _lastStateFlush = now;
        _live.Update(d => d with { InboundQueue = _inbox.Reader.Count });
    }

    private void FlushHistory(bool includeState)
    {
        var periods = new List<PeriodTotal>();
        var states = new List<VariableState>();
        if (includeState)
        {
            var trim = UtcNow.AddDays(-33);
            foreach (var runtime in _byId.Values.SelectMany(d => d.Variables.Values).OfType<DigitalRuntime>())
                runtime.TakePending(periods, states, trim);
        }

        var batch = new HistoryBatch { Analog = _collector.Analog, Digital = _collector.Digital, Periods = periods, States = states };
        if (batch.IsEmpty) return;
        _collector = new HistoryCollector();
        _history.Post(batch);
    }

    private void Publish(DeviceRuntime device)
    {
        _live.Publish(device.Snapshot);
        foreach (var variable in device.Variables.Values) _live.Publish(variable.Snapshot);
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var now = UtcNow;
        var devices = await _devices.ListAsync(ct);
        var known = _byId.Values.SelectMany(d => d.Variables.Keys).ToHashSet();
        ILookup<int, PeriodTotal>? periods = null;
        Dictionary<int, VariableState>? states = null;
        if (devices.SelectMany(d => d.Variables).Any(v => !known.Contains(v.Id)))
        {
            states = (await _store.LoadStatesAsync(ct)).ToDictionary(s => s.VariableId);
            periods = (await _store.LoadPeriodsAsync(now.AddDays(-33), now.AddDays(1), null, ct)).ToLookup(p => p.VariableId);
        }

        foreach (var removed in _byId.Keys.Except(devices.Select(d => d.Id)).ToList()) _byId.Remove(removed);
        foreach (var device in devices)
        {
            if (_byId.TryGetValue(device.Id, out var runtime)) runtime.Update(device, now);
            else _byId[device.Id] = runtime = new DeviceRuntime(device, now);

            foreach (var variable in device.Variables)
            {
                if (runtime.Variables.TryGetValue(variable.Id, out var existing)) existing.Variable = variable;
                else runtime.Variables[variable.Id] = VariableRuntime.Create(variable, states!.GetValueOrDefault(variable.Id), periods![variable.Id], _clock);
            }
            Publish(runtime);
        }

        _byHardware.Clear();
        foreach (var runtime in _byId.Values.Where(r => r.Device.HardwareId is not null)) _byHardware[runtime.Device.HardwareId!] = runtime;
        _live.Retain(_byId.Values.SelectMany(d => d.Variables.Keys).ToHashSet(), _byId.Keys.ToHashSet());
        await _alarms.LoadAsync(now, _byId, ct);
    }
}
