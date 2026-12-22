using System.Threading.Channels;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeControl.Insight.Application.Acquisition;

/// <summary>Fila entre a aquisição e o banco. É limitada para que um disco parado não consuma toda a memória.</summary>
public sealed class HistoryQueue(LiveDataStore live)
{
    private const int Capacity = 20_000;
    private readonly Channel<HistoryBatch> _channel = Channel.CreateBounded<HistoryBatch>(
        new BoundedChannelOptions(Capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    internal ChannelReader<HistoryBatch> Reader => _channel.Reader;

    public void Post(HistoryBatch batch)
    {
        if (_channel.Writer.TryWrite(batch)) return;
        live.Update(d => d with { HistoryLost = d.HistoryLost + batch.Analog.Count + batch.Digital.Count });
    }

    public void Complete() => _channel.Writer.TryComplete();
}

/// <summary>Grava o histórico em lotes, com nova tentativa quando o banco falha.</summary>
public sealed class HistoryWriter(HistoryQueue queue, IHistoryStore store, ISettingsStore settings, LiveDataStore live, ILogger<HistoryWriter> logger)
    : IHostedService, IAsyncDisposable
{
    private const int MaxBatches = 200;
    private static readonly TimeSpan ShutdownLimit = TimeSpan.FromSeconds(8);
    private readonly CancellationTokenSource _abort = new();
    private Task _loop = Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _loop = Task.Run(RunAsync, CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>Espera a fila esvaziar antes de encerrar, com limite de tempo para não prender o fechamento.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Complete();
        _abort.CancelAfter(ShutdownLimit);
        await _loop;
    }

    private async Task RunAsync()
    {
        var pending = new List<HistoryBatch>();
        var delay = TimeSpan.FromSeconds(1);
        try
        {
            while (await queue.Reader.WaitToReadAsync(_abort.Token))
            {
                while (pending.Count < MaxBatches && queue.Reader.TryRead(out var batch)) pending.Add(batch);
                while (pending.Count > 0)
                {
                    try
                    {
                        await store.WriteAsync(pending, settings.Get<ExternalDatabaseSettings>().Destination, _abort.Token);
                        var written = pending.Sum(b => b.Analog.Count + b.Digital.Count);
                        pending.Clear();
                        delay = TimeSpan.FromSeconds(1);
                        live.Update(d => d with { HistoryWritten = d.HistoryWritten + written, HistoryQueue = queue.Reader.Count, DatabaseError = null });
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogError(ex, "Falha ao gravar o histórico; nova tentativa em {Delay}", delay);
                        live.Update(d => d with { HistoryQueue = queue.Reader.Count + pending.Count, DatabaseError = ex.Message });
                        await Task.Delay(delay, _abort.Token);
                        delay = TimeSpan.FromSeconds(Math.Min(30, delay.TotalSeconds * 2));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Gravação do histórico interrompida no encerramento com {Count} lotes pendentes", pending.Count + queue.Reader.Count);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _abort.CancelAsync();
        await _loop;
        _abort.Dispose();
    }
}
