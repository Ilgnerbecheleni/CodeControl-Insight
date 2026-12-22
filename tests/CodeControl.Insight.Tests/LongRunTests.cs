using CodeControl.Insight.Communication.Simulation;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Devices;
using Xunit.Abstractions;

namespace CodeControl.Insight.Tests;

/// <summary>
/// Vinte placas publicando dez vezes mais rápido que o normal, com quedas de rede no caminho.
/// Dura 20 segundos por padrão; para um teste longo, defina INSIGHT_SOAK_MINUTES (por exemplo, 480 para oito horas).
/// </summary>
public class LongRunTests(ITestOutputHelper output)
{
    private const int BoardCount = 20;

    [Fact]
    public async Task Operacao_continua_nao_perde_pulsos_nem_acumula_filas()
    {
        var duration = double.TryParse(Environment.GetEnvironmentVariable("INSIGHT_SOAK_MINUTES"), out var minutes) ? TimeSpan.FromMinutes(minutes) : TimeSpan.FromSeconds(20);
        await using var app = await TestHost.StartAsync();
        var connection = new BoardConnection("127.0.0.1", app.Port, "insight", TestHost.BrokerPassword);
        var boards = new List<(SimulatedBoard Board, Device Device, Variable Counter)>();
        for (var i = 0; i < BoardCount; i++)
        {
            var id = $"CC-LONGO-{i:000}";
            var device = await app.AddPairedAsync(id, d => d.Variables.Single(v => v.Channel == "DI1").Configure("Contador", true, new DigitalSettings { Mode = DigitalMode.Counter }));
            var board = new SimulatedBoard(id, TimeProvider.System, i);
            await board.ConnectAsync(connection, default);
            await board.StepAsync(default);
            boards.Add((board, device, device.Variables.Single(v => v.Channel == "DI1")));
        }
        await TestHost.Until(() => boards.All(b => app.Live.Variable(b.Counter.Id)?.Counter is not null));
        foreach (var (board, _, _) in boards) board.SetPulseRate("DI1", 1200);

        var end = DateTime.UtcNow + duration;
        var warmUp = DateTime.UtcNow + duration / 4;
        long baseline = 0, peak = 0, cycles = 0;
        var maxQueue = 0;
        while (DateTime.UtcNow < end)
        {
            // Uma placa diferente perde a conexão a cada dez ciclos e volta cinco ciclos depois.
            var affected = boards[(int)(cycles / 10 % BoardCount)].Board;
            if (cycles % 10 == 0) await affected.SetOnlineAsync(false);
            if (cycles % 10 == 5) await affected.SetOnlineAsync(true);
            await Task.WhenAll(boards.Select(b => b.Board.StepAsync(default)));
            await Task.Delay(100);
            cycles++;

            maxQueue = Math.Max(maxQueue, app.Live.Diagnostics.InboundQueue);
            if (cycles % 50 != 0) continue;
            var memory = GC.GetTotalMemory(forceFullCollection: true);
            if (baseline == 0 && DateTime.UtcNow > warmUp) baseline = memory;
            if (baseline != 0) peak = Math.Max(peak, memory);
        }

        foreach (var (board, _, _) in boards)
        {
            board.SetPulseRate("DI1", 0);
            await board.SetOnlineAsync(true);
            await board.StepAsync(default);
        }
        long Expected(SimulatedBoard board) => board.State.Digital.Single(d => d.Channel == "DI1").Counter;
        await TestHost.Until(() => boards.All(b => app.Live.Variable(b.Counter.Id)!.Counter!.Total == Expected(b.Board)), 30);
        await TestHost.Until(() => app.Live.Diagnostics is { InboundQueue: 0, HistoryQueue: 0 }, 30);

        var diagnostics = app.Live.Diagnostics;
        output.WriteLine($"{duration}: {diagnostics.Received} mensagens, {diagnostics.HistoryWritten} registros, fila máxima {maxQueue}, memória {baseline / 1024 / 1024.0:0.0} -> {peak / 1024 / 1024.0:0.0} MB");
        Assert.True(diagnostics.Received > cycles * BoardCount / 2);
        Assert.Equal(0, diagnostics.HistoryLost);
        Assert.Null(diagnostics.DatabaseError);
        Assert.True(maxQueue < 1000, $"a fila de entrada chegou a {maxQueue}");
        Assert.True(peak - baseline < 40 * 1024 * 1024, $"a memória cresceu de {baseline:N0} para {peak:N0} bytes");
        foreach (var (board, _, _) in boards) await board.DisposeAsync();
    }
}
