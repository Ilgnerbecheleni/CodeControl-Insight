using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Dashboards;
using CodeControl.Insight.Persistence.External;
using CodeControl.Insight.Persistence.Local;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeControl.Insight.Persistence;

public static class PersistenceServices
{
    public static IServiceCollection AddInsightPersistence(this IServiceCollection services, string databasePath)
    {
        var database = new LocalDatabase(databasePath);
        services.AddSingleton(database);
        services.AddDbContextFactory<InsightDbContext>(o => o.UseSqlite(database.ConnectionString));
        services.AddSingleton<IDeviceRepository, DeviceRepository>();
        services.AddSingleton<IAlarmRepository, AlarmRepository>();
        services.AddSingleton<IUserRepository, UserRepository>();
        services.AddSingleton<IAuditLog, AuditLog>();
        services.AddSingleton<IDashboardRepository, DashboardRepository>();
        services.AddSingleton<SettingsStore>();
        services.AddSingleton<ISettingsStore>(p => p.GetRequiredService<SettingsStore>());
        services.AddSingleton<HistoryStore>();
        services.AddSingleton<IHistoryStore>(p => p.GetRequiredService<HistoryStore>());
        services.AddSingleton<ExternalDatabase>();
        services.AddSingleton<IHistoryReader, HistoryReaderRouter>();
        services.AddSingleton<SyncWorker>();
        services.AddSingleton<IExternalDatabaseService>(p => p.GetRequiredService<SyncWorker>());
        services.AddHostedService(p => p.GetRequiredService<SyncWorker>());
        services.AddSingleton<IDatabaseMaintenance, DatabaseMaintenance>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddHostedService<MaintenanceWorker>();
        return services;
    }

    /// <summary>Cria ou atualiza o banco e carrega as configurações. Deve terminar antes de iniciar os serviços.</summary>
    public static async Task InitializeInsightDatabaseAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        await services.GetRequiredService<LocalDatabase>().InitializeAsync(services.GetRequiredService<IDbContextFactory<InsightDbContext>>(), ct);
        await services.GetRequiredService<SettingsStore>().LoadAsync(ct);
    }
}
