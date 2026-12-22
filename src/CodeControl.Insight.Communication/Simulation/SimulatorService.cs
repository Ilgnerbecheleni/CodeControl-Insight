using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeControl.Insight.Communication.Simulation;

/// <summary>Mantém as placas virtuais do modo demonstração ligadas ao broker interno.</summary>
public sealed class SimulatorService(ISettingsStore settings, ISecretProtector secrets, TimeProvider clock, ILogger<SimulatorService> logger) : BackgroundService, ISimulator
{
    public static readonly IReadOnlyList<string> DefaultBoards = ["CC-SIM-0001", "CC-SIM-0002", "CC-SIM-0003"];

    private readonly Dictionary<string, SimulatedBoard> _boards = DefaultBoards.Select((id, i) => new SimulatedBoard(id, clock, i + 1)).ToDictionary(b => b.HardwareId);

    public IReadOnlyList<SimulatedBoardState> Boards => [.. _boards.Values.Select(b => b.State)];

    public void SetAnalog(string hardwareId, string channel, SimulatedSignal signal, double milliamps) => _boards[hardwareId].SetAnalog(channel, signal, milliamps);
    public void SetDigital(string hardwareId, string channel, bool state) => _boards[hardwareId].SetDigital(channel, state);
    public void SetPulseRate(string hardwareId, string channel, double pulsesPerMinute) => _boards[hardwareId].SetPulseRate(channel, pulsesPerMinute);
    public void Pulse(string hardwareId, string channel) => _boards[hardwareId].Pulse(channel);
    public void Restart(string hardwareId) => _boards[hardwareId].Restart();

    // A queda acontece em segundo plano: a interface não espera a rede.
    public void SetOnline(string hardwareId, bool online) => _ = Task.Run(async () =>
    {
        try
        {
            await _boards[hardwareId].SetOnlineAsync(online);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha ao alterar a conexão da placa simulada {Board}", hardwareId);
        }
    });

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(_boards.Values.Select(b => RunAsync(b, stoppingToken)));

    private async Task RunAsync(SimulatedBoard board, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var broker = settings.Get<InternalBrokerSettings>();
                await board.ConnectAsync(new BoardConnection("127.0.0.1", broker.Port, broker.UserName, secrets.Unprotect(broker.PasswordProtected) ?? ""), ct);
                await board.StepAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogDebug(ex, "Placa simulada {Board} aguardando o broker", board.HardwareId);
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(board.PublishIntervalSeconds), clock, ct);
            }
            catch (OperationCanceledException) { }
        }
        await board.DisposeAsync();
    }
}
