using System.Collections.Concurrent;
using CodeControl.Insight.Application.Abstractions;

namespace CodeControl.Insight.Application.Devices;

/// <summary>Placas que se anunciaram pelo tópico de identificação, com o instante do último sinal.</summary>
public sealed class DiscoveryRegistry
{
    private readonly ConcurrentDictionary<string, (InfoFrame Info, bool Online)> _boards = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<CommandAckFrame>> _waiting = new();

    public event Action? Changed;

    public IReadOnlyList<InfoFrame> Online => [.. _boards.Values.Where(b => b.Online).Select(b => b.Info).OrderBy(b => b.HardwareId, StringComparer.Ordinal)];

    public InfoFrame? Find(string hardwareId) => _boards.TryGetValue(hardwareId, out var board) ? board.Info : null;

    public void Observe(DeviceFrame frame)
    {
        switch (frame)
        {
            case InfoFrame info:
                _boards.AddOrUpdate(info.HardwareId, (info, true), (_, old) => (info, old.Online));
                break;
            case StatusFrame status:
                if (!_boards.TryGetValue(status.HardwareId, out var known) || known.Online == status.Online) return;
                _boards[status.HardwareId] = (known.Info, status.Online);
                break;
            case CommandAckFrame ack:
                if (_waiting.TryRemove(ack.RequestId, out var waiter)) waiter.TrySetResult(ack);
                return;
            default:
                return;
        }
        Changed?.Invoke();
    }

    /// <summary>Esquece as placas anunciadas, por exemplo quando a conexão com o broker é refeita.</summary>
    public void Clear()
    {
        _boards.Clear();
        Changed?.Invoke();
    }

    internal async Task<CommandAckFrame?> WaitAckAsync(string requestId, Func<Task<bool>> send, TimeSpan timeout, CancellationToken ct)
    {
        var waiter = _waiting[requestId] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (!await send()) return null;
            return await waiter.Task.WaitAsync(timeout, ct);
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            _waiting.TryRemove(requestId, out _);
        }
    }
}
