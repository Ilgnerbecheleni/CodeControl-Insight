using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Alarms;
using CodeControl.Insight.Application.Devices;
using CodeControl.Insight.Application.History;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Communication.Mqtt;
using CodeControl.Insight.Communication.Simulation;
using CodeControl.Insight.Dashboards;
using CodeControl.Insight.Infrastructure.Reports;
using CodeControl.Insight.Infrastructure.Security;
using CodeControl.Insight.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace CodeControl.Insight.Infrastructure.Hosting;

public sealed record InsightHostOptions(string DataFolder, bool IsDemo)
{
    public string DatabasePath => Path.Combine(DataFolder, IsDemo ? "insight-demo.db" : "insight.db");
    public string LogFolder => Path.Combine(DataFolder, "Logs");

    /// <summary>Pasta padrão. A demonstração usa uma subpasta própria e nunca toca nos dados reais.</summary>
    public static InsightHostOptions Default(bool isDemo)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodeControl", "Insight");
        return new(isDemo ? Path.Combine(root, "Demo") : root, isDemo);
    }
}

/// <summary>
/// Monta o núcleo completo sem nenhuma referência à interface. É o ponto de partida para uma futura
/// execução como serviço do Windows.
/// </summary>
public static class InsightHost
{
    public static IHost Build(InsightHostOptions options, Action<IServiceCollection>? configure = null)
    {
        var builder = new HostApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddSerilog(new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
            .WriteTo.File(Path.Combine(options.LogFolder, "insight-.log"), rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: 10 * 1024 * 1024, rollOnFileSizeLimit: true, retainedFileCountLimit: 14)
            .CreateLogger(), dispose: true);

        var services = builder.Services;
        services.Configure<HostOptions>(o =>
        {
            o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore;
            o.ShutdownTimeout = TimeSpan.FromSeconds(15);
        });
        services.AddSingleton(options);
        services.AddSingleton(new RuntimeMode(options.IsDemo));
        services.AddSingleton(TimeProvider.System);

        // Serviços iniciam nesta ordem e param na ordem inversa: a comunicação cala primeiro, o banco grava por último.
        services.AddInsightPersistence(options.DatabasePath);
        services.AddSingleton<LiveDataStore>();
        services.AddSingleton<ILiveData>(p => p.GetRequiredService<LiveDataStore>());
        services.AddSingleton<HistoryQueue>();
        services.AddHostedService<HistoryWriter>();
        services.AddSingleton<AcquisitionEngine>();
        services.AddSingleton<IFrameSink>(p => p.GetRequiredService<AcquisitionEngine>());
        services.AddHostedService(p => p.GetRequiredService<AcquisitionEngine>());

        services.AddSingleton<DiscoveryRegistry>();
        services.AddSingleton<CommunicationService>();
        services.AddSingleton<ICommunicationService>(p => p.GetRequiredService<CommunicationService>());
        services.AddSingleton<IDeviceCommandSender>(p => p.GetRequiredService<CommunicationService>());
        services.AddHostedService(p => p.GetRequiredService<CommunicationService>());
        if (options.IsDemo)
        {
            services.AddSingleton<SimulatorService>();
            services.AddSingleton<ISimulator>(p => p.GetRequiredService<SimulatorService>());
            services.AddHostedService(p => p.GetRequiredService<SimulatorService>());
            services.AddSingleton<DemoSeeder>();
        }

        services.AddSingleton<SessionService>();
        services.AddSingleton<ISession>(p => p.GetRequiredService<SessionService>());
        services.AddSingleton<UserService>();
        services.AddSingleton<BoardLink>();
        services.AddSingleton<DeviceService>();
        services.AddSingleton<AlarmService>();
        services.AddSingleton<HistoryService>();
        services.AddSingleton<ReportService>();
        services.AddSingleton<ConfigurationService>();
        services.AddSingleton<DashboardService>();
        services.AddSingleton<ILicenseService, UnlimitedLicenseService>();
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<INetworkInfo, NetworkInfo>();
        services.AddSingleton<IReportExporter, ReportExporter>();
        if (OperatingSystem.IsWindows()) services.AddSingleton<ISecretProtector, DpapiSecretProtector>();

        configure?.Invoke(services);
        return builder.Build();
    }

    /// <summary>Prepara o banco e as configurações e então inicia os serviços.</summary>
    public static async Task InitializeAndStartAsync(this IHost host, CancellationToken ct = default)
    {
        await host.Services.InitializeInsightDatabaseAsync(ct);
        await host.Services.GetRequiredService<ConfigurationService>().EnsureDefaultsAsync(ct);
        if (host.Services.GetService<DemoSeeder>() is { } demo) await demo.PrepareAsync(ct);
        await host.StartAsync(ct);
        host.Services.GetRequiredService<ILogger<InsightHostOptions>>().LogInformation("Insight iniciado");
    }
}
