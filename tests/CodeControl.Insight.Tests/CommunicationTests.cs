using System.Net;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Devices;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Communication.Mqtt;
using CodeControl.Insight.Communication.Simulation;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Devices;
using MQTTnet;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace CodeControl.Insight.Tests;

public class CommunicationTests
{
    private static async Task<(IMqttClient Client, MqttClientConnectResultCode Code)> ConnectAsync(int port, string clientId, string password = TestHost.BrokerPassword)
    {
        var client = new MqttClientFactory().CreateMqttClient();
        var result = await client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).WithClientId(clientId).WithCredentials("insight", password).Build());
        return (client, result.ResultCode);
    }

    [Fact]
    public async Task Broker_interno_recusa_senha_errada_e_client_id_invalido()
    {
        await using var app = await TestHost.StartAsync();
        Assert.Equal(MqttClientConnectResultCode.BadUserNameOrPassword, (await ConnectAsync(app.Port, "CC-AQ-0001", "errada")).Code);
        Assert.Equal(MqttClientConnectResultCode.ClientIdentifierNotValid, (await ConnectAsync(app.Port, "a/b")).Code);
        Assert.Equal(MqttClientConnectResultCode.Success, (await ConnectAsync(app.Port, "CC-AQ-0001")).Code);
    }

    [Fact]
    public async Task Placa_nao_publica_nem_le_em_nome_de_outra()
    {
        await using var app = await TestHost.StartAsync();
        var device = await app.AddPairedAsync("CC-AQ-0002");
        var (intruder, _) = await ConnectAsync(app.Port, "CC-AQ-0001");
        await intruder.PublishStringAsync("codecontrol/CC-AQ-0002/telemetry", """{"schemaVersion":1,"deviceId":"CC-AQ-0002","analog":{"AI1":10}}""", MqttQualityOfServiceLevel.AtLeastOnce);
        var subscription = await intruder.SubscribeAsync("codecontrol/#");
        Assert.True((int)subscription.Items.Single().ResultCode >= 128);
        await Task.Delay(200);
        Assert.NotEqual(DeviceConnectionState.Online, app.Live.Device(device.Id).State);
    }

    [Fact]
    public async Task Placa_simulada_e_pareada_monitorada_e_detectada_offline_pelo_last_will()
    {
        await using var app = await TestHost.StartAsync();
        await using var board = new SimulatedBoard("CC-SIM-0009", TimeProvider.System, 1);
        await board.ConnectAsync(new BoardConnection("127.0.0.1", app.Port, "insight", TestHost.BrokerPassword), default);
        var service = app.Get<DeviceService>();
        await TestHost.Until(() => app.Get<DiscoveryRegistry>().Online.Count == 1);

        // Em uso real, a placa simulada não é oferecida; aqui o pareamento direto exercita o protocolo.
        Assert.Empty(await service.ListAvailableBoardsAsync());
        Assert.True(await service.IdentifyAsync("CC-SIM-0009"));
        var device = await service.CreateAndPairAsync("Caldeira", "Sala 1", "CC-SIM-0009", null);
        Assert.Equal("1.0.0-sim", device.FirmwareVersion);
        await Assert.ThrowsAsync<DomainException>(() => service.CreateAndPairAsync("Outra", "Sala 2", "CC-SIM-0009", null));
        Assert.Single(await service.ListAsync());
        await TestHost.Until(() => app.Get<DiscoveryRegistry>().Find("CC-SIM-0009")!.Owner == app.Get<ISettingsStore>().Get<InstallationSettings>().InstallationId);

        await board.StepAsync(default);
        await TestHost.Until(() => app.Live.Device(device.Id).State == DeviceConnectionState.Online);

        var di1 = device.Variables.Single(v => v.Channel == "DI1");
        var result = await service.ConfigureAsync(device.Id, di1.Id, "Produção", true, new DigitalSettings { Mode = DigitalMode.Counter, Edge = CountEdge.Both });
        Assert.Equal(BoardConfigurationResult.Applied, result);
        await board.StepAsync(default);
        board.Pulse("DI1");
        await board.StepAsync(default);
        await TestHost.Until(() => app.Live.Variable(di1.Id)?.Counter?.Total == 2);

        await board.SetOnlineAsync(false);
        await TestHost.Until(() => app.Live.Device(device.Id).State == DeviceConnectionState.Offline, 5);
    }

    [Fact]
    public async Task Placa_de_outra_instalacao_e_recusada()
    {
        await using var app = await TestHost.StartAsync();
        var registry = app.Get<DiscoveryRegistry>();
        registry.Observe(new InfoFrame("CC-AQ-0007", DateTime.UtcNow) { Model = "CC-ACQ-4AI4DI", Owner = "outra", Capabilities = ["pair"] });
        registry.Observe(new InfoFrame("CC-AQ-0008", DateTime.UtcNow) { Model = "CC-ACQ-4AI4DI", RequiresCode = true, Capabilities = ["pair"] });
        var service = app.Get<DeviceService>();
        Assert.Contains("outra instalação", (await Assert.ThrowsAsync<DomainException>(() => service.CreateAndPairAsync("A", "B", "CC-AQ-0007", null))).Message);
        Assert.Equal("Code", (await Assert.ThrowsAsync<ValidationException>(() => service.CreateAndPairAsync("A", "B", "CC-AQ-0008", " "))).Errors.Single().Field);
        Assert.Empty(await service.ListAsync());
    }

    [Fact]
    public async Task Conexao_externa_recebe_dados_e_reconecta()
    {
        var port = TestHost.FreePort();
        var options = new MqttServerOptionsBuilder().WithDefaultEndpoint().WithDefaultEndpointPort(port).WithDefaultEndpointBoundIPAddress(IPAddress.Loopback).WithDefaultEndpointBoundIPV6Address(IPAddress.None).Build();
        var external = new MqttServerFactory().CreateMqttServer(options);
        await external.StartAsync();
        await using var app = await TestHost.StartAsync();
        var device = await app.AddPairedAsync("CC-AQ-0001");
        var communication = app.Get<ICommunicationService>();
        var connection = new ExternalConnection { Name = "Nuvem", Host = "127.0.0.1", Port = port, UseTls = false, BaseTopic = "cliente/codecontrol" };
        Assert.True((await communication.TestAsync(connection, "", default)).Success);
        await app.Get<ConfigurationService>().SaveConnectionAsync(connection, "");
        await TestHost.Until(() => communication.Links.Any(l => l is { Name: "Nuvem", State: LinkState.Connected }));

        await Publish(external, 1);
        await TestHost.Until(() => app.Live.Device(device.Id).State == DeviceConnectionState.Online);

        await external.StopAsync();
        await TestHost.Until(() => communication.Links.Any(l => l is { Name: "Nuvem", State: LinkState.Failed }));
        external = new MqttServerFactory().CreateMqttServer(options);
        await external.StartAsync();
        await TestHost.Until(() => communication.Links.Any(l => l is { Name: "Nuvem", State: LinkState.Connected }));
        await Publish(external, 2);
        await TestHost.Until(() => app.Live.Device(device.Id).Sequence == 2);
        await external.StopAsync();

        static Task Publish(MqttServer server, int sequence) => server.InjectApplicationMessage("cliente/codecontrol/CC-AQ-0001/telemetry",
            $$"""{"schemaVersion":1,"deviceId":"CC-AQ-0001","bootId":"b","sequence":{{sequence}},"analog":{"AI1":10} }""");
    }

    [Fact]
    public async Task Teste_de_conexao_explica_a_falha()
    {
        await using var app = await TestHost.StartAsync();
        var service = app.Get<ICommunicationService>();
        var refused = await service.TestAsync(new ExternalConnection { Host = "127.0.0.1", Port = TestHost.FreePort(), UseTls = false }, "", default);
        Assert.Equal((false, "O broker recusou a conexão nesta porta."), (refused.Success, refused.Message));
        var login = await service.TestAsync(new ExternalConnection { Host = "127.0.0.1", Port = app.Port, UseTls = false, UserName = "x" }, "y", default);
        Assert.Equal("Usuário ou senha recusados pelo broker.", login.Message);
        var dns = await service.TestAsync(new ExternalConnection { Host = "nao-existe.invalid", UseTls = false }, "", default);
        Assert.Equal("O endereço do broker não foi encontrado.", dns.Message);
    }

    [Theory]
    [InlineData("192.168.0.10", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.31.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::ffff:192.168.1.1", true)]
    public void Broker_interno_so_atende_rede_local(string address, bool expected) => Assert.Equal(expected, InternalBroker.IsPrivate(IPAddress.Parse(address)));

    [Fact]
    public async Task Modo_demonstracao_funciona_sem_hardware()
    {
        await using var app = await TestHost.StartAsync(demo: true);
        var service = app.Get<DeviceService>();
        var devices = await service.ListAsync();
        Assert.Equal(2, devices.Count);
        await TestHost.Until(() => devices.All(d => app.Live.Device(d.Id).State == DeviceConnectionState.Online));
        var free = Assert.Single(await service.ListAvailableBoardsAsync());
        var added = await service.CreateAndPairAsync("Estufa", "Lab", free.HardwareId, null);
        await TestHost.Until(() => app.Live.Device(added.Id).State == DeviceConnectionState.Online);
        app.Get<ISimulator>().SetOnline(free.HardwareId, false);
        await TestHost.Until(() => app.Live.Device(added.Id).State == DeviceConnectionState.Offline);
        Assert.False(File.Exists(Path.Combine(app.Folder, "insight.db")));
    }
}
