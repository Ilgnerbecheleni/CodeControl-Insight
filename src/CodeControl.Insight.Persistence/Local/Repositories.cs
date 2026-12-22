using System.Collections.Concurrent;
using System.Text.Json;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Dashboards;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.Security;
using Microsoft.EntityFrameworkCore;

namespace CodeControl.Insight.Persistence.Local;

internal sealed class DeviceRepository(IDbContextFactory<InsightDbContext> factory) : IDeviceRepository
{
    public async Task<IReadOnlyList<Device>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.Devices.AsNoTracking().OrderBy(d => d.Name).ToListAsync(cancellationToken);
    }

    public async Task<Device?> FindAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
    }

    public async Task<Device?> FindByHardwareIdAsync(string hardwareId, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.HardwareId == hardwareId, cancellationToken);
    }

    public async Task AddAsync(Device device, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Devices.Add(device);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(Device device, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Devices.Update(device);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var table in HistoryTables.All)
        {
            // O nome da tabela vem de uma lista fixa do código; o identificador vai como parâmetro.
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync(
                $"DELETE FROM {table} WHERE VariableId IN (SELECT Id FROM Variables WHERE DeviceId = {{0}})", [id], cancellationToken);
#pragma warning restore EF1002
        }
        await db.AlarmEvents.Where(a => a.DeviceId == id).ExecuteDeleteAsync(cancellationToken);
        await db.Devices.Where(d => d.Id == id).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}

internal sealed class AlarmRepository(IDbContextFactory<InsightDbContext> factory) : IAlarmRepository
{
    public async Task<IReadOnlyList<AlarmRule>> ListRulesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.AlarmRules.AsNoTracking().OrderBy(r => r.Name).ToListAsync(cancellationToken);
    }

    public async Task SaveRuleAsync(AlarmRule rule, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.AlarmRules.Update(rule);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteRuleAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await db.AlarmRules.Where(r => r.Id == id).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AlarmEvent>> ListPendingEventsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.AlarmEvents.AsNoTracking()
            .Where(a => a.NormalizedAtUtc == null || a.AcknowledgedAtUtc == null)
            .OrderByDescending(a => a.ActivatedAtUtc).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AlarmEvent>> QueryEventsAsync(DateTime fromUtc, DateTime toUtc, int skip, int take, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.AlarmEvents.AsNoTracking()
            .Where(a => a.ActivatedAtUtc >= fromUtc && a.ActivatedAtUtc <= toUtc)
            .OrderByDescending(a => a.ActivatedAtUtc).ThenByDescending(a => a.Id)
            .Skip(skip).Take(take).ToListAsync(cancellationToken);
    }

    public async Task SaveEventAsync(AlarmEvent alarmEvent, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.AlarmEvents.Update(alarmEvent);
        await db.SaveChangesAsync(cancellationToken);
    }
}

internal sealed class UserRepository(IDbContextFactory<InsightDbContext> factory) : IUserRepository
{
    public async Task<IReadOnlyList<User>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.Users.AsNoTracking().OrderBy(u => u.DisplayName).ToListAsync(cancellationToken);
    }

    public async Task<User?> FindByNameAsync(string userName, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserName == userName, cancellationToken);
    }

    public async Task SaveAsync(User user, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Users.Update(user);
        await db.SaveChangesAsync(cancellationToken);
    }
}

internal sealed class AuditLog(IDbContextFactory<InsightDbContext> factory, ISession session, TimeProvider clock) : IAuditLog
{
    public async Task WriteAsync(string action, string detail, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.AuditLog.Add(new AuditEntry
        {
            AtUtc = clock.GetUtcNow().UtcDateTime,
            UserName = session.Current?.UserName ?? "sistema",
            Action = action,
            Detail = detail
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AuditEntry>> ListAsync(int take, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.AuditLog.AsNoTracking().OrderByDescending(a => a.Id).Take(take).ToListAsync(cancellationToken);
    }
}

internal sealed class DashboardRepository(IDbContextFactory<InsightDbContext> factory) : IDashboardRepository
{
    public async Task<IReadOnlyList<Dashboard>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var rows = await db.Dashboards.AsNoTracking().Include(d => d.Widgets).OrderBy(d => d.Name).ToListAsync(cancellationToken);
        return [.. rows.Select(ToDomain)];
    }

    public async Task SaveAsync(Dashboard dashboard, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var row = await db.Dashboards.Include(d => d.Widgets).FirstOrDefaultAsync(d => d.Id == dashboard.Id, cancellationToken);
        if (row is null) db.Dashboards.Add(row = new DashboardRow { Id = dashboard.Id, CreatedAtUtc = dashboard.CreatedAtUtc });
        row.Name = dashboard.Name;
        row.IsHome = dashboard.IsHome;

        // Regravar os componentes é mais simples e seguro que calcular diferenças; são poucas dezenas de linhas.
        db.RemoveRange(row.Widgets);
        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();
        db.AddRange(dashboard.Widgets.Select((w, i) => new DashboardWidgetRow
        {
            Id = w.Id,
            DashboardId = dashboard.Id,
            Position = i,
            Type = w.Type.ToString(),
            X = w.X,
            Y = w.Y,
            Width = w.Width,
            Height = w.Height,
            Options = JsonSerializer.Serialize(w.Options, InsightDbContext.Json)
        }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await db.Dashboards.Where(d => d.Id == id).ExecuteDeleteAsync(cancellationToken);
    }

    private static Dashboard ToDomain(DashboardRow row) => new()
    {
        Id = row.Id,
        Name = row.Name,
        IsHome = row.IsHome,
        CreatedAtUtc = row.CreatedAtUtc,
        Widgets = [.. row.Widgets.OrderBy(w => w.Position)
            .Where(w => Enum.TryParse<WidgetType>(w.Type, out _))
            .Select(w => new Widget(w.Id, Enum.Parse<WidgetType>(w.Type), w.X, w.Y, w.Width, w.Height,
                JsonSerializer.Deserialize<WidgetOptions>(w.Options, InsightDbContext.Json) ?? new WidgetOptions()))]
    };
}

/// <summary>
/// Configurações em cache. A leitura é síncrona e barata porque a aquisição consulta a cada mensagem;
/// o carregamento acontece uma vez, na inicialização.
/// </summary>
public sealed class SettingsStore(IDbContextFactory<InsightDbContext> factory) : ISettingsStore
{
    private readonly ConcurrentDictionary<string, object> _cache = new();
    private Dictionary<string, string> _raw = [];

    public event Action<Type>? Changed;

    public async Task LoadAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        _raw = await db.Settings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        _cache.Clear();
    }

    public T Get<T>() where T : class, new() => (T)_cache.GetOrAdd(typeof(T).Name, key =>
        _raw.TryGetValue(key, out var json) ? JsonSerializer.Deserialize<T>(json, InsightDbContext.Json) ?? new T() : new T());

    public async Task SaveAsync<T>(T value, CancellationToken cancellationToken = default) where T : class, new()
    {
        var key = typeof(T).Name;
        var json = JsonSerializer.Serialize(value, InsightDbContext.Json);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        if (await db.Settings.FindAsync([key], cancellationToken) is { } row) row.Value = json;
        else db.Settings.Add(new SettingRow { Key = key, Value = json });
        await db.SaveChangesAsync(cancellationToken);
        _cache[key] = value;
        Changed?.Invoke(typeof(T));
    }
}
