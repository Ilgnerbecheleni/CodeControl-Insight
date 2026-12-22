using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Communication.Protocol;
using CodeControl.Insight.Domain.Devices;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;

namespace CodeControl.Insight.Communication.Simulation;

/// <summary>Endereço e credenciais usados pela placa virtual, os mesmos que uma placa real receberia.</summary>
public sealed record BoardConnection(string Host, int Port, string UserName, string Password);

/// <summary>Placa 4AI/4DI virtual. Conecta por MQTT de verdade, então exercita todo o caminho dos dados.</summary>
public sealed class SimulatedBoard(string hardwareId, TimeProvider clock, int seed) : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static readonly string[] AnalogChannels = ["AI1", "AI2", "AI3", "AI4"];
    private static readonly string[] DigitalChannels = ["DI1", "DI2", "DI3", "DI4"];

    private sealed class Input
    {
        public SimulatedSignal Signal;
        public double Manual = 12, Current = 12;
        public bool State;
        public double Rate, Phase, RunSeconds;
        public long Counter;
        public CountEdge Edge = CountEdge.Rising;
    }

    private readonly Lock _lock = new();
    private readonly Random _random = new(seed);
    private readonly Dictionary<string, Input> _inputs = AnalogChannels.Concat(DigitalChannels).ToDictionary(c => c, _ => new Input());
    private IMqttClient? _client;
    private BoardConnection? _connection;
    private string _bootId = NewBoot();
    private DateTimeOffset _bootedAt = clock.GetUtcNow();
    private DateTimeOffset _lastStep = clock.GetUtcNow();
    private long _sequence;
    private string? _owner;
    private bool _online = true;

    public string HardwareId { get; } = hardwareId;
    public int PublishIntervalSeconds { get; private set; } = 1;

    public SimulatedBoardState State
    {
        get
        {
            lock (_lock)
                return new(HardwareId, _online && _client is { IsConnected: true }, _bootId,
                    [.. AnalogChannels.Select(c => (c, i: _inputs[c])).Select(x => new SimulatedAnalog(x.c, x.i.Signal, x.i.Manual, x.i.Current))],
                    [.. DigitalChannels.Select(c => (c, i: _inputs[c])).Select(x => new SimulatedDigital(x.c, x.i.State, x.i.Rate, x.i.Counter, (long)x.i.RunSeconds))]);
        }
    }

    public void SetAnalog(string channel, SimulatedSignal signal, double milliamps)
    {
        lock (_lock) (_inputs[channel].Signal, _inputs[channel].Manual) = (signal, Math.Clamp(milliamps, 0, 24));
    }

    public void SetDigital(string channel, bool state)
    {
        lock (_lock) Change(_inputs[channel], state);
    }

    public void SetPulseRate(string channel, double perMinute)
    {
        lock (_lock) _inputs[channel].Rate = Math.Clamp(perMinute, 0, 6000);
    }

    public void Pulse(string channel)
    {
        lock (_lock)
        {
            var input = _inputs[channel];
            var before = input.State;
            Change(input, !before);
            Change(input, before);
        }
    }

    /// <summary>Reinicia a placa: novo bootId, sequência do zero e contadores perdidos, o pior caso para o aplicativo.</summary>
    public void Restart()
    {
        lock (_lock)
        {
            _bootId = NewBoot();
            _bootedAt = clock.GetUtcNow();
            _sequence = 0;
            foreach (var input in _inputs.Values) (input.Counter, input.RunSeconds) = (0, 0);
        }
    }

    public async Task SetOnlineAsync(bool online)
    {
        _online = online;
        // Descartar o cliente fecha o socket sem DISCONNECT: o broker publica a mensagem de Last Will.
        if (!online) Interlocked.Exchange(ref _client, null)?.Dispose();
        else await EnsureConnectedAsync(CancellationToken.None);
    }

    public async Task ConnectAsync(BoardConnection connection, CancellationToken ct)
    {
        _connection = connection;
        await EnsureConnectedAsync(ct);
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (!_online || _connection is not { } target || _client is { IsConnected: true }) return;
        Interlocked.Exchange(ref _client, null)?.Dispose();
        var client = new MqttClientFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync += OnCommandAsync;
        var options = new MqttClientOptionsBuilder()
            .WithTcpServer(target.Host, target.Port)
            .WithProtocolVersion(MqttProtocolVersion.V311)
            .WithClientId(HardwareId)
            .WithCredentials(target.UserName, target.Password)
            .WithTimeout(TimeSpan.FromSeconds(5))
            .WithWillTopic(Topic(ProtocolTopics.Status))
            .WithWillPayload(StatusPayload(false, "lastWill"))
            .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .WithWillRetain()
            .Build();
        var result = await client.ConnectAsync(options, ct);
        if (result.ResultCode != MqttClientConnectResultCode.Success)
        {
            client.Dispose();
            throw new InvalidOperationException($"Broker recusou a placa simulada: {result.ResultCode}");
        }
        _client = client;
        await client.SubscribeAsync(Topic(ProtocolTopics.Config), MqttQualityOfServiceLevel.AtLeastOnce, ct);
        await PublishAsync(ProtocolTopics.Status, StatusPayload(true, null), true);
        await PublishInfoAsync();
    }

    /// <summary>Avança os sinais e publica uma telemetria.</summary>
    public async Task StepAsync(CancellationToken ct)
    {
        string payload;
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            var elapsed = Math.Clamp((now - _lastStep).TotalSeconds, 0, 5);
            _lastStep = now;
            Advance(now, elapsed);
            payload = JsonSerializer.Serialize(new
            {
                SchemaVersion = MessageParser.SchemaVersion,
                DeviceId = HardwareId,
                BootId = _bootId,
                Sequence = ++_sequence,
                Timestamp = now.UtcDateTime,
                Analog = AnalogChannels.ToDictionary(c => c, c => Math.Round(_inputs[c].Current, 3)),
                Digital = DigitalChannels.ToDictionary(c => c, c => _inputs[c].State),
                Counters = DigitalChannels.ToDictionary(c => c, c => _inputs[c].Counter),
                RuntimeSeconds = DigitalChannels.ToDictionary(c => c, c => (long)_inputs[c].RunSeconds),
                Rssi = -55 - _random.Next(12),
                UptimeSeconds = (long)(now - _bootedAt).TotalSeconds
            }, Json);
        }
        if (!_online) return;
        await EnsureConnectedAsync(ct);
        await PublishAsync(ProtocolTopics.Telemetry, payload, false);
    }

    /// <summary>Corrente da variação automática: uma onda lenta, de horas, somada a uma rápida, de minutos.</summary>
    public static double AutomaticSignal(double unixSeconds, int channelIndex, int seed) =>
        11.5 + 1.2 * channelIndex
        + 2.4 * Math.Sin(2 * Math.PI * (unixSeconds / (9000 + 2600 * channelIndex) + seed * 0.13))
        + 0.6 * Math.Sin(2 * Math.PI * (unixSeconds / (240 + 90 * channelIndex) + seed * 0.13));

    private void Advance(DateTimeOffset now, double elapsed)
    {
        var t = now.ToUnixTimeMilliseconds() / 1000.0;
        for (var i = 0; i < AnalogChannels.Length; i++)
        {
            var input = _inputs[AnalogChannels[i]];
            input.Current = input.Signal switch
            {
                SimulatedSignal.Manual => input.Manual,
                SimulatedSignal.BrokenWire => 0,
                _ => AutomaticSignal(t, i, seed) + 0.06 * (_random.NextDouble() - 0.5)
            };
        }
        foreach (var channel in DigitalChannels)
        {
            var input = _inputs[channel];
            if (input.Rate > 0)
            {
                // Cada pulso completo tem uma subida e uma descida; a fase guarda a fração que sobrou.
                input.Phase += input.Rate / 60 * elapsed;
                for (; input.Phase >= 1; input.Phase--)
                {
                    Change(input, !input.State);
                    Change(input, !input.State);
                }
            }
            if (input.State) input.RunSeconds += elapsed;
        }
    }

    private static void Change(Input input, bool state)
    {
        if (input.State == state) return;
        input.State = state;
        if (input.Edge == CountEdge.Both || input.Edge == CountEdge.Rising == state) input.Counter++;
    }

    private async Task OnCommandAsync(MqttApplicationMessageReceivedEventArgs args)
    {
        using var document = JsonDocument.Parse(args.ApplicationMessage.Payload);
        var root = document.RootElement;
        var requestId = root.GetProperty("requestId").GetString();
        var installation = root.TryGetProperty("installationId", out var i) ? i.GetString() : null;
        var result = "accepted";
        switch (root.GetProperty("action").GetString())
        {
            case "pair" when _owner is not null && _owner != installation:
                result = "ownedByOther";
                break;
            case "pair":
                _owner = installation;
                break;
            case "release":
                if (_owner == installation) _owner = null;
                break;
            case "configure":
                if (root.TryGetProperty("publishIntervalSeconds", out var interval)) PublishIntervalSeconds = Math.Clamp(interval.GetInt32(), 1, 60);
                if (root.TryGetProperty("counterEdges", out var edges))
                    lock (_lock)
                        foreach (var edge in edges.EnumerateObject())
                            if (_inputs.TryGetValue(edge.Name, out var input) && Enum.TryParse<CountEdge>(edge.Value.GetString(), true, out var value)) input.Edge = value;
                break;
        }
        await PublishAsync(ProtocolTopics.ConfigAck, JsonSerializer.Serialize(new { SchemaVersion = MessageParser.SchemaVersion, DeviceId = HardwareId, RequestId = requestId, Result = result }, Json), false);
        await PublishInfoAsync();
    }

    private Task PublishInfoAsync() => PublishAsync(ProtocolTopics.Info, JsonSerializer.Serialize(new
    {
        SchemaVersion = MessageParser.SchemaVersion,
        DeviceId = HardwareId,
        Model = DeviceModel.Acquisition4Ai4Di.Code,
        Firmware = "1.0.0-sim",
        HardwareRevision = "A",
        Capabilities = new[] { DeviceCapability.Pair, DeviceCapability.Identify, DeviceCapability.Config },
        Pairing = new { Owner = _owner, RequiresCode = false },
        Simulated = true
    }, Json), true);

    private string StatusPayload(bool online, string? reason) =>
        JsonSerializer.Serialize(new { SchemaVersion = MessageParser.SchemaVersion, DeviceId = HardwareId, Online = online, Reason = reason }, Json);

    private async Task PublishAsync(string subject, string payload, bool retain)
    {
        if (_client is { IsConnected: true } client)
            await client.PublishStringAsync(Topic(subject), payload, MqttQualityOfServiceLevel.AtLeastOnce, retain);
    }

    private string Topic(string subject) => ProtocolTopics.Build(ProtocolTopics.DefaultBase, HardwareId, subject);

    private static string NewBoot() => $"boot-{Guid.NewGuid().ToString("N")[..8]}";

    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _client, null)?.Dispose();
        return ValueTask.CompletedTask;
    }
}
