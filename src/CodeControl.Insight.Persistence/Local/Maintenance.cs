using System.Globalization;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeControl.Insight.Persistence.Local;

/// <summary>Retenção do histórico. Apaga em fatias de um dia para nunca segurar o banco por muito tempo.</summary>
internal sealed class DatabaseMaintenance(LocalDatabase database, IDbContextFactory<InsightDbContext> factory, ISettingsStore settings, TimeProvider clock) : IDatabaseMaintenance
{
    private const long DayMs = 86_400_000;

    public async Task<DatabaseInfo> GetInfoAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        return new(database.Path, await SizeAsync(connection, cancellationToken), await CountAsync(connection, cancellationToken));
    }

    public async Task<long> CleanupAsync(CancellationToken cancellationToken)
    {
        var policy = settings.Get<RetentionSettings>();
        var now = clock.GetUtcNow().UtcDateTime;
        var cutoff = UnixMs.From(now.AddDays(-policy.RetentionDays));
        await using var connection = await database.OpenAsync(cancellationToken);

        long removed = 0;
        while (await OldestAsync(connection, cancellationToken) is { } oldest && oldest < cutoff)
            removed += await DeleteBeforeAsync(connection, Math.Min(oldest + DayMs, cutoff), cancellationToken);

        // Limites de quantidade e tamanho avançam o corte dia a dia, sempre preservando as últimas 24 horas.
        while (await OldestAsync(connection, cancellationToken) is { } oldest && oldest < UnixMs.From(now) - DayMs)
        {
            var tooMany = policy.MaxRecords is { } max && await CountAsync(connection, cancellationToken) > max;
            var tooBig = policy.MaxDatabaseMegabytes is { } mb && await SizeAsync(connection, cancellationToken) > mb * 1024L * 1024;
            if (!tooMany && !tooBig) break;
            removed += await DeleteBeforeAsync(connection, Math.Min(oldest + DayMs, UnixMs.From(now) - DayMs), cancellationToken);
        }

        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var alarmCutoff = now.AddDays(-policy.RetentionDays);
        await db.AlarmEvents.Where(a => a.ActivatedAtUtc < alarmCutoff && a.NormalizedAtUtc != null && a.AcknowledgedAtUtc != null).ExecuteDeleteAsync(cancellationToken);
        if (removed > 0) await ExecuteAsync(connection, "PRAGMA incremental_vacuum(20000);", null, cancellationToken);
        return removed;
    }

    private static async Task<long> DeleteBeforeAsync(SqliteConnection connection, long cutoff, CancellationToken ct)
    {
        long removed = 0;
        // Percorrer por variável usa a chave primária e dispensa um índice extra só para a limpeza.
        foreach (var (table, column) in new[] { (HistoryTables.Analog, "SourceMs"), (HistoryTables.Digital, "SourceMs"), (HistoryTables.Periods, "BucketMs") })
            foreach (var variable in await VariablesAsync(connection, table, ct))
                removed += await ExecuteAsync(connection, $"DELETE FROM {table} WHERE VariableId = {variable} AND {column} < $cutoff", cutoff, ct);
        return removed;
    }

    /// <summary>Lista as variáveis presentes saltando pelo índice, sem varrer a tabela.</summary>
    private static async Task<List<long>> VariablesAsync(SqliteConnection connection, string table, CancellationToken ct)
    {
        var result = new List<long>();
        long? last = long.MinValue;
        while (last is not null)
        {
            last = await ScalarAsync(connection, $"SELECT MIN(VariableId) FROM {table} WHERE VariableId > {last}", ct);
            if (last is { } found) result.Add(found);
        }
        return result;
    }

    private static async Task<long?> OldestAsync(SqliteConnection connection, CancellationToken ct)
    {
        long? oldest = null;
        foreach (var (table, column) in new[] { (HistoryTables.Analog, "SourceMs"), (HistoryTables.Digital, "SourceMs"), (HistoryTables.Periods, "BucketMs") })
            foreach (var variable in await VariablesAsync(connection, table, ct))
                if (await ScalarAsync(connection, $"SELECT MIN({column}) FROM {table} WHERE VariableId = {variable}", ct) is { } value && (oldest is null || value < oldest))
                    oldest = value;
        return oldest;
    }

    private static async Task<long> CountAsync(SqliteConnection connection, CancellationToken ct) =>
        await ScalarAsync(connection, "SELECT (SELECT COUNT(*) FROM AnalogSamples) + (SELECT COUNT(*) FROM DigitalEvents) + (SELECT COUNT(*) FROM PeriodTotals)", ct) ?? 0;

    private static async Task<long> SizeAsync(SqliteConnection connection, CancellationToken ct) =>
        ((await ScalarAsync(connection, "PRAGMA page_count", ct) ?? 0) - (await ScalarAsync(connection, "PRAGMA freelist_count", ct) ?? 0)) * (await ScalarAsync(connection, "PRAGMA page_size", ct) ?? 0);

    private static async Task<long?> ScalarAsync(SqliteConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(ct) is long value ? value : null;
    }

    private static async Task<int> ExecuteAsync(SqliteConnection connection, string sql, long? cutoff, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (cutoff is { } value) command.Parameters.AddWithValue("$cutoff", value);
        return await command.ExecuteNonQueryAsync(ct);
    }
}

internal sealed class BackupService(LocalDatabase database, TimeProvider clock) : IBackupService
{
    private const string Prefix = "insight-";

    public string DefaultFolder => Path.Combine(Path.GetDirectoryName(database.Path)!, "Backups");

    public Task<BackupFile> CreateAsync(string folder, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        Directory.CreateDirectory(folder);
        var now = clock.GetLocalNow();
        var path = Path.Combine(folder, $"{Prefix}{now:yyyyMMdd-HHmmss}.db");
        var partial = path + ".parcial";
        // A API de backup do SQLite copia um retrato consistente sem parar a aquisição.
        await using (var source = await database.OpenAsync(cancellationToken))
        await using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = partial, Pooling = false }.ToString()))
        {
            await target.OpenAsync(cancellationToken);
            source.BackupDatabase(target);
            await using var command = target.CreateCommand();
            command.CommandText = "PRAGMA journal_mode = DELETE;";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        File.Move(partial, path, true);
        return new BackupFile(path, now.UtcDateTime, new FileInfo(path).Length);
    }, cancellationToken);

    public IReadOnlyList<BackupFile> List(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        return [.. new DirectoryInfo(folder).EnumerateFiles($"{Prefix}*.db")
            .Select(f => new BackupFile(f.FullName, CreatedAt(f), f.Length)).OrderByDescending(f => f.CreatedUtc)];
    }

    private static DateTime CreatedAt(FileInfo file) =>
        DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file.Name)[Prefix.Length..], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var time)
            ? time
            : file.LastWriteTimeUtc;

    public Task ScheduleRestoreAsync(string path, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        try
        {
            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('Devices', 'Variables', 'AnalogSamples', '__EFMigrationsHistory')";
            if ((long)(await command.ExecuteScalarAsync(cancellationToken))! != 4) throw new DomainException("O arquivo escolhido não é um backup do CodeControl Insight.");
            command.CommandText = "PRAGMA quick_check";
            if ((string?)await command.ExecuteScalarAsync(cancellationToken) != "ok") throw new DomainException("O backup está danificado e não pode ser restaurado.");
        }
        catch (SqliteException)
        {
            throw new DomainException("O arquivo escolhido não é um backup do CodeControl Insight ou não pôde ser lido.");
        }
        File.Copy(path, database.PendingRestorePath, true);
    }, cancellationToken);
}

/// <summary>Executa a limpeza de hora em hora e o backup automático uma vez por dia.</summary>
internal sealed class MaintenanceWorker(IDatabaseMaintenance maintenance, IBackupService backup, ISettingsStore settings, TimeProvider clock, ILogger<MaintenanceWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), clock, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
            do
            {
                await TryAsync("limpeza", CleanupAsync, stoppingToken);
                await TryAsync("backup", BackupAsync, stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }

    private async Task TryAsync(string name, Func<CancellationToken, Task> action, CancellationToken ct)
    {
        try
        {
            await action(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Falha na rotina de {Name}", name);
        }
    }

    private async Task CleanupAsync(CancellationToken ct)
    {
        if (!settings.Get<RetentionSettings>().AutoCleanup) return;
        var removed = await maintenance.CleanupAsync(ct);
        if (removed > 0) logger.LogInformation("Limpeza automática removeu {Count} registros", removed);
    }

    private async Task BackupAsync(CancellationToken ct)
    {
        var options = settings.Get<BackupSettings>();
        var now = clock.GetUtcNow().UtcDateTime;
        if (!options.Automatic || options.LastBackupUtc is { } last && now - last < TimeSpan.FromHours(24)) return;
        var folder = options.Folder.Length > 0 ? options.Folder : backup.DefaultFolder;
        await backup.CreateAsync(folder, ct);
        await settings.SaveAsync(options with { LastBackupUtc = now }, ct);
        foreach (var old in backup.List(folder).Skip(options.KeepCopies)) File.Delete(old.Path);
    }
}
