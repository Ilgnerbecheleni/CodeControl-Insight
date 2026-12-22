using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodeControl.Insight.Persistence.Local;

/// <summary>Arquivo SQLite em uso. Reúne caminho, abertura de conexões e preparação na partida.</summary>
public sealed class LocalDatabase(string path)
{
    private const string PendingRestoreSuffix = ".restore";

    public string Path { get; } = path;
    public string PendingRestorePath => Path + PendingRestoreSuffix;

    public string ConnectionString { get; } = new SqliteConnectionStringBuilder
    {
        DataSource = path,
        ForeignKeys = true,
        DefaultTimeout = 30
    }.ToString();

    public async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        // NORMAL com WAL preserva a integridade em queda de energia e evita um fsync por transação.
        command.CommandText = "PRAGMA synchronous = NORMAL;";
        await command.ExecuteNonQueryAsync(ct);
        return connection;
    }

    /// <summary>Aplica uma restauração agendada, cria o arquivo se preciso e executa as migrações.</summary>
    public async Task InitializeAsync(IDbContextFactory<InsightDbContext> factory, CancellationToken ct)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        ApplyPendingRestore();
        await using (var connection = await OpenAsync(ct))
        {
            await using var command = connection.CreateCommand();
            // auto_vacuum só tem efeito antes da primeira tabela; permite devolver espaço ao disco aos poucos.
            command.CommandText = "PRAGMA auto_vacuum = INCREMENTAL; PRAGMA journal_mode = WAL;";
            await command.ExecuteNonQueryAsync(ct);
        }
        await using var db = await factory.CreateDbContextAsync(ct);
        if ((await db.Database.GetAppliedMigrationsAsync(ct)).Any() && (await db.Database.GetPendingMigrationsAsync(ct)).Any()) await CopyBeforeUpgradeAsync(ct);
        await db.Database.MigrateAsync(ct);
    }

    /// <summary>Guarda o banco como estava antes de uma versão nova alterar a estrutura.</summary>
    internal async Task<string> CopyBeforeUpgradeAsync(CancellationToken ct)
    {
        var copy = $"{Path}.antes-da-atualizacao-{DateTime.Now:yyyyMMdd-HHmmss}";
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "VACUUM INTO $copy";
        command.Parameters.AddWithValue("$copy", copy);
        await command.ExecuteNonQueryAsync(ct);
        return copy;
    }

    private void ApplyPendingRestore()
    {
        if (!File.Exists(PendingRestorePath)) return;
        SqliteConnection.ClearAllPools();
        if (File.Exists(Path))
        {
            // O banco substituído é preservado para o caso de o usuário ter escolhido o backup errado.
            // O WAL acompanha o arquivo: sem ele, os últimos registros seriam perdidos.
            var kept = $"{Path}.antes-da-restauracao-{DateTime.Now:yyyyMMdd-HHmmss}";
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                if (File.Exists(Path + suffix)) File.Move(Path + suffix, kept + suffix);
        }
        File.Move(PendingRestorePath, Path);
    }
}
