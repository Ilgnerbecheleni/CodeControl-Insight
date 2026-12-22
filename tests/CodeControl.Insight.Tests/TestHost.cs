using System.Net;
using System.Net.Sockets;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Infrastructure.Hosting;
using CodeControl.Insight.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CodeControl.Insight.Tests;

/// <summary>Aplicação completa, sem interface, em uma pasta temporária e com porta própria.</summary>
public sealed class TestHost : IAsyncDisposable
{
    public const string BrokerPassword = "senha-do-broker";
    private readonly bool _deleteFolder;

    private TestHost(IHost host, string folder, int port, bool deleteFolder) => (Host, Folder, Port, _deleteFolder) = (host, folder, port, deleteFolder);

    public IHost Host { get; }
    public string Folder { get; }
    public int Port { get; }
    public ILiveData Live => Get<ILiveData>();
    public AcquisitionEngine Engine => Get<AcquisitionEngine>();

    public T Get<T>() where T : notnull => Host.Services.GetRequiredService<T>();

    public static async Task<TestHost> StartAsync(string? folder = null, bool demo = false, Func<TestHost, Task>? beforeStart = null)
    {
        var keep = folder is not null;
        folder ??= Directory.CreateTempSubdirectory("insight-tests-").FullName;
        var host = InsightHost.Build(new InsightHostOptions(folder, demo), s => s.AddSingleton<ISecretProtector, PlainProtector>());
        var port = FreePort();
        var result = new TestHost(host, folder, port, !keep);
        if (!demo)
        {
            await host.Services.InitializeInsightDatabaseAsync();
            var settings = result.Get<ISettingsStore>();
            await settings.SaveAsync(new InternalBrokerSettings { Port = port, ListenMode = BrokerListenMode.ThisComputer, PasswordProtected = PlainProtector.Encode(BrokerPassword) });
        }
        if (beforeStart is not null) await beforeStart(result);
        await host.InitializeAndStartAsync();
        if (!demo)
        {
            if (await result.Get<SessionService>().HasUsersAsync()) await result.Get<SessionService>().LoginAsync("admin", "senha-forte-1");
            else await result.Get<UserService>().CreateFirstAdministratorAsync("Administrador", "admin", "senha-forte-1");
            await Until(() => result.Get<ICommunicationService>().Links[0].State == LinkState.Connected);
        }
        return result;
    }

    public static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public static async Task Until(Func<bool> condition, int seconds = 15)
    {
        var limit = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException("A condição esperada não aconteceu a tempo.");
            await Task.Delay(25);
        }
    }

    /// <summary>Cadastra um dispositivo já associado, sem depender de uma placa conectada.</summary>
    public async Task<Device> AddPairedAsync(string hardwareId, Action<Device>? configure = null)
    {
        var device = Device.Create($"Dispositivo {hardwareId}", "Laboratório", DateTime.UtcNow);
        device.Pair(hardwareId, "1.0", DateTime.UtcNow);
        configure?.Invoke(device);
        await Get<IDeviceRepository>().AddAsync(device);
        await Engine.ReloadAsync();
        return device;
    }

    public async ValueTask DisposeAsync()
    {
        await Host.StopAsync();
        Host.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (_deleteFolder) Directory.Delete(Folder, true);
    }
}

/// <summary>Substitui a DPAPI, que só existe no Windows.</summary>
public sealed class PlainProtector : ISecretProtector
{
    public static string Encode(string text) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));
    public string Protect(string plainText) => Encode(plainText);
    public string? Unprotect(string? protectedText) => string.IsNullOrEmpty(protectedText) ? null : System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedText));
}
