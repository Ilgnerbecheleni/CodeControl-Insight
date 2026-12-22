namespace CodeControl.Insight.Application.Abstractions;

/// <summary>Define se o aplicativo está em demonstração. Nesse modo o banco e o broker são exclusivos.</summary>
public sealed record RuntimeMode(bool IsDemo);

public enum SimulatedSignal
{
    Wave,
    Manual,
    BrokenWire
}

public sealed record SimulatedAnalog(string Channel, SimulatedSignal Signal, double ManualMilliamps, double CurrentMilliamps);

public sealed record SimulatedDigital(string Channel, bool State, double PulsesPerMinute, long Counter, long RuntimeSeconds);

public sealed record SimulatedBoardState(string HardwareId, bool Online, string BootId, IReadOnlyList<SimulatedAnalog> Analog, IReadOnlyList<SimulatedDigital> Digital);

/// <summary>Placas virtuais que falam o mesmo protocolo MQTT das reais.</summary>
public interface ISimulator
{
    IReadOnlyList<SimulatedBoardState> Boards { get; }
    void SetAnalog(string hardwareId, string channel, SimulatedSignal signal, double milliamps);
    void SetDigital(string hardwareId, string channel, bool state);

    /// <summary>Gera pulsos continuamente. Zero volta ao controle manual do estado.</summary>
    void SetPulseRate(string hardwareId, string channel, double pulsesPerMinute);
    void Pulse(string hardwareId, string channel);

    /// <summary>Falso derruba a conexão sem aviso, como uma queda de energia ou de rede.</summary>
    void SetOnline(string hardwareId, bool online);
    void Restart(string hardwareId);
}
