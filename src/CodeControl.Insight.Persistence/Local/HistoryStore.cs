using System.Data.Common;
using System.Runtime.CompilerServices;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.History;
using Microsoft.Data.Sqlite;

namespace CodeControl.Insight.Persistence.Local;

internal static class HistoryTables
{
    public const string Analog = "AnalogSamples";
    public const string Digital = "DigitalEvents";
    public const string Periods = "PeriodTotals";
    public const string States = "VariableStates";
    public const string Outbox = "SyncOutbox";

    public static readonly string[] All = [Analog, Digital, Periods, States, Outbox];

    /// <summary>
    /// Chave (variável, instante) agrupada no próprio índice: consultas por período leem páginas vizinhas
    /// e regravar a mesma leitura não gera duplicidade. Instantes em milissegundos desde 1970, em UTC.
    /// </summary>
    public const string CreateSql = """
        CREATE TABLE AnalogSamples (
            VariableId INTEGER NOT NULL,
            SourceMs   INTEGER NOT NULL,
            ReceivedMs INTEGER NOT NULL,
            Raw        REAL NULL,
            Value      REAL NULL,
            Quality    INTEGER NOT NULL,
            PRIMARY KEY (VariableId, SourceMs)
        ) WITHOUT ROWID;

        CREATE TABLE DigitalEvents (
            VariableId INTEGER NOT NULL,
            SourceMs   INTEGER NOT NULL,
            ReceivedMs INTEGER NOT NULL,
            State      INTEGER NULL,
            Quality    INTEGER NOT NULL,
            PRIMARY KEY (VariableId, SourceMs)
        ) WITHOUT ROWID;

        CREATE TABLE PeriodTotals (
            VariableId INTEGER NOT NULL,
            BucketMs   INTEGER NOT NULL,
            Pulses     INTEGER NOT NULL,
            RunSeconds REAL NOT NULL,
            OffSeconds REAL NOT NULL,
            Starts     INTEGER NOT NULL,
            PRIMARY KEY (VariableId, BucketMs)
        ) WITHOUT ROWID;

        CREATE TABLE VariableStates (
            VariableId              INTEGER NOT NULL PRIMARY KEY,
            Mode                    INTEGER NOT NULL,
            BootId                  TEXT NULL,
            LastPulses              INTEGER NULL,
            LastRuntimeSeconds      INTEGER NULL,
            LastMessageMs           INTEGER NULL,
            State                   INTEGER NULL,
            StateSinceMs            INTEGER NULL,
            Pulses                  INTEGER NOT NULL,
            Events                  INTEGER NOT NULL,
            FirstEventMs            INTEGER NULL,
            LastEventMs             INTEGER NULL,
            ResetAtMs               INTEGER NULL,
            RunSeconds              REAL NOT NULL,
            OffSeconds              REAL NOT NULL,
            Starts                  INTEGER NOT NULL,
            LastOperationSeconds    REAL NULL,
            CurrentOperationSeconds REAL NOT NULL,
            MaintenanceBaseSeconds  REAL NOT NULL
        );

        CREATE TABLE SyncOutbox (
            Id         INTEGER PRIMARY KEY AUTOINCREMENT,
            Kind       INTEGER NOT NULL,
            VariableId INTEGER NOT NULL,
            TimeMs     INTEGER NOT NULL,
            ReceivedMs INTEGER NOT NULL,
            Raw        REAL NULL,
            Value      REAL NULL,
            Quality    INTEGER NOT NULL,
            Pulses     INTEGER NOT NULL,
            RunSeconds REAL NOT NULL,
            OffSeconds REAL NOT NULL,
            Starts     INTEGER NOT NULL
        );
        """;
}

internal static class UnixMs
{
    public static long From(DateTime utc) => (utc.Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond;
    public static DateTime ToUtc(long ms) => DateTime.UnixEpoch.AddMilliseconds(ms);
    public static object Nullable(DateTime? utc) => utc is { } value ? From(value) : DBNull.Value;
}

/// <summary>Leitura e escrita do histórico local. Usa comandos preparados e uma transação por lote.</summary>
internal sealed class HistoryStore(LocalDatabase database) : IHistoryStore, IHistoryReader
{
    public async Task WriteAsync(IReadOnlyList<HistoryBatch> batches, HistoryDestination destination, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var local = destination != HistoryDestination.ExternalOnly;
        var external = destination != HistoryDestination.LocalOnly;

        await using var analog = Command(connection, transaction,
            "INSERT OR IGNORE INTO AnalogSamples VALUES ($v, $s, $r, $raw, $val, $q)", "$v", "$s", "$r", "$raw", "$val", "$q");
        await using var digital = Command(connection, transaction,
            "INSERT OR IGNORE INTO DigitalEvents VALUES ($v, $s, $r, $st, $q)", "$v", "$s", "$r", "$st", "$q");
        await using var period = Command(connection, transaction,
            "INSERT OR REPLACE INTO PeriodTotals VALUES ($v, $b, $p, $run, $off, $n)", "$v", "$b", "$p", "$run", "$off", "$n");
        await using var outbox = Command(connection, transaction, """
            INSERT INTO SyncOutbox (Kind, VariableId, TimeMs, ReceivedMs, Raw, Value, Quality, Pulses, RunSeconds, OffSeconds, Starts)
            VALUES ($k, $v, $t, $r, $raw, $val, $q, $p, $run, $off, $n)
            """, "$k", "$v", "$t", "$r", "$raw", "$val", "$q", "$p", "$run", "$off", "$n");
        await using var state = Command(connection, transaction,
            "INSERT OR REPLACE INTO VariableStates VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19)",
            [.. Enumerable.Range(1, 19).Select(i => "$" + i)]);

        foreach (var batch in batches)
        {
            foreach (var s in batch.Analog)
            {
                var (source, received) = (UnixMs.From(s.SourceUtc), UnixMs.From(s.ReceivedUtc));
                if (local) await ExecuteAsync(analog, cancellationToken, s.VariableId, source, received, s.Raw, s.Value, (int)s.Quality);
                if (external) await ExecuteAsync(outbox, cancellationToken, 0, s.VariableId, source, received, s.Raw, s.Value, (int)s.Quality, 0, 0.0, 0.0, 0);
            }
            foreach (var e in batch.Digital)
            {
                var (source, received) = (UnixMs.From(e.SourceUtc), UnixMs.From(e.ReceivedUtc));
                double? value = e.State is { } on ? on ? 1 : 0 : null;
                if (local) await ExecuteAsync(digital, cancellationToken, e.VariableId, source, received, value, (int)e.Quality);
                if (external) await ExecuteAsync(outbox, cancellationToken, 1, e.VariableId, source, received, null, value, (int)e.Quality, 0, 0.0, 0.0, 0);
            }
            // Os totais ficam sempre no banco local: contadores e horímetros dependem deles na partida.
            foreach (var p in batch.Periods)
            {
                var bucket = UnixMs.From(p.BucketUtc);
                await ExecuteAsync(period, cancellationToken, p.VariableId, bucket, p.Pulses, p.RunSeconds, p.OffSeconds, p.Starts);
                if (external) await ExecuteAsync(outbox, cancellationToken, 2, p.VariableId, bucket, bucket, null, null, 0, p.Pulses, p.RunSeconds, p.OffSeconds, p.Starts);
            }
            foreach (var s in batch.States)
            {
                await ExecuteAsync(state, cancellationToken, s.VariableId, (int)s.Mode, s.BootId, s.LastPulses, s.LastRuntimeSeconds,
                    UnixMs.Nullable(s.LastMessageUtc), s.State is { } on ? on ? 1 : 0 : null, UnixMs.Nullable(s.StateSinceUtc), s.Pulses, s.Events,
                    UnixMs.Nullable(s.FirstEventUtc), UnixMs.Nullable(s.LastEventUtc), UnixMs.Nullable(s.ResetAtUtc),
                    s.RunSeconds, s.OffSeconds, s.Starts, s.LastOperationSeconds, s.CurrentOperationSeconds, s.MaintenanceBaseSeconds);
            }
        }
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<VariableState>> LoadStatesAsync(CancellationToken cancellationToken)
    {
        var result = new List<VariableState>();
        await foreach (var r in QueryAsync("SELECT * FROM VariableStates", [], cancellationToken))
        {
            result.Add(new VariableState
            {
                VariableId = r.GetInt32(0),
                Mode = (DigitalMode)r.GetInt32(1),
                BootId = r.IsDBNull(2) ? null : r.GetString(2),
                LastPulses = r.LongOrNull(3),
                LastRuntimeSeconds = r.LongOrNull(4),
                LastMessageUtc = r.UtcOrNull(5),
                State = r.IsDBNull(6) ? null : r.GetInt32(6) != 0,
                StateSinceUtc = r.UtcOrNull(7),
                Pulses = r.GetInt64(8),
                Events = r.GetInt64(9),
                FirstEventUtc = r.UtcOrNull(10),
                LastEventUtc = r.UtcOrNull(11),
                ResetAtUtc = r.UtcOrNull(12),
                RunSeconds = r.GetDouble(13),
                OffSeconds = r.GetDouble(14),
                Starts = r.GetInt64(15),
                LastOperationSeconds = r.DoubleOrNull(16),
                CurrentOperationSeconds = r.GetDouble(17),
                MaintenanceBaseSeconds = r.GetDouble(18)
            });
        }
        return result;
    }

    public async Task<IReadOnlyList<PeriodTotal>> LoadPeriodsAsync(DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<int>? variableIds, CancellationToken cancellationToken)
    {
        // Os identificadores são inteiros vindos do domínio, então a lista pode compor o texto sem risco.
        var filter = variableIds is null ? "" : $" AND VariableId IN ({string.Join(',', variableIds)})";
        var result = new List<PeriodTotal>();
        await foreach (var r in QueryAsync($"SELECT * FROM PeriodTotals WHERE BucketMs >= $from AND BucketMs < $to{filter} ORDER BY VariableId, BucketMs",
            [("$from", UnixMs.From(PeriodBucket.StartOf(fromUtc))), ("$to", UnixMs.From(toUtc))], cancellationToken))
        {
            result.Add(new PeriodTotal(r.GetInt32(0), UnixMs.ToUtc(r.GetInt64(1)))
            {
                Pulses = r.GetInt64(2),
                RunSeconds = r.GetDouble(3),
                OffSeconds = r.GetDouble(4),
                Starts = r.GetInt64(5)
            });
        }
        return result;
    }

    public Task<IReadOnlyList<PeriodTotal>> ReadPeriodsAsync(IReadOnlyCollection<int> variableIds, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken) =>
        LoadPeriodsAsync(fromUtc, toUtc, variableIds, cancellationToken);

    public async IAsyncEnumerable<AnalogSample> StreamAnalogAsync(int variableId, DateTime fromUtc, DateTime toUtc, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var r in QueryAsync("SELECT * FROM AnalogSamples WHERE VariableId = $v AND SourceMs >= $from AND SourceMs <= $to ORDER BY SourceMs",
            Range(variableId, fromUtc, toUtc), cancellationToken))
            yield return HistoryMapper.Analog(r);
    }

    public async IAsyncEnumerable<DigitalEvent> StreamDigitalAsync(int variableId, DateTime fromUtc, DateTime toUtc, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var r in QueryAsync("SELECT * FROM DigitalEvents WHERE VariableId = $v AND SourceMs >= $from AND SourceMs <= $to ORDER BY SourceMs",
            Range(variableId, fromUtc, toUtc), cancellationToken))
            yield return HistoryMapper.Digital(r);
    }

    public async Task<DigitalEvent?> FindDigitalBeforeAsync(int variableId, DateTime utc, CancellationToken cancellationToken)
    {
        await foreach (var r in QueryAsync("SELECT * FROM DigitalEvents WHERE VariableId = $v AND SourceMs < $t ORDER BY SourceMs DESC LIMIT 1",
            [("$v", variableId), ("$t", UnixMs.From(utc))], cancellationToken))
            return HistoryMapper.Digital(r);
        return null;
    }

    public async Task<IReadOnlyList<AnalogSample>> ReadAnalogPageAsync(int variableId, DateTime fromUtc, DateTime toUtc, QualityFilter filter, int skip, int take, CancellationToken cancellationToken)
    {
        var result = new List<AnalogSample>();
        await foreach (var r in QueryAsync(PageSql(HistoryTables.Analog, filter), PageArguments(variableId, fromUtc, toUtc, skip, take), cancellationToken)) result.Add(HistoryMapper.Analog(r));
        return result;
    }

    public async Task<IReadOnlyList<DigitalEvent>> ReadDigitalPageAsync(int variableId, DateTime fromUtc, DateTime toUtc, QualityFilter filter, int skip, int take, CancellationToken cancellationToken)
    {
        var result = new List<DigitalEvent>();
        await foreach (var r in QueryAsync(PageSql(HistoryTables.Digital, filter), PageArguments(variableId, fromUtc, toUtc, skip, take), cancellationToken)) result.Add(HistoryMapper.Digital(r));
        return result;
    }

    private static string PageSql(string table, QualityFilter filter) =>
        $"SELECT * FROM {table} WHERE VariableId = $v AND SourceMs >= $from AND SourceMs <= $to{HistoryMapper.FilterSql(filter, "Quality")} ORDER BY SourceMs DESC LIMIT $take OFFSET $skip";

    private static (string, object)[] Range(int variableId, DateTime from, DateTime to) =>
        [("$v", variableId), ("$from", UnixMs.From(from)), ("$to", UnixMs.From(to))];

    private static (string, object)[] PageArguments(int variableId, DateTime from, DateTime to, int skip, int take) =>
        [.. Range(variableId, from, to), ("$take", take), ("$skip", skip)];

    private async IAsyncEnumerable<DbDataReader> QueryAsync(string sql, (string Name, object Value)[] arguments, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in arguments) command.Parameters.AddWithValue(name, value);
        // O provedor SQLite é síncrono por dentro; quem chama a partir da interface já está fora da thread dela.
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) yield return reader;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql, params string[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var name in parameters) command.Parameters.Add(new SqliteParameter { ParameterName = name });
        return command;
    }

    private static Task ExecuteAsync(SqliteCommand command, CancellationToken ct, params object?[] values)
    {
        for (var i = 0; i < values.Length; i++) command.Parameters[i].Value = values[i] ?? DBNull.Value;
        return command.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>Mapeamento comum aos bancos local e externos: as colunas têm a mesma ordem em todos.</summary>
internal static class HistoryMapper
{
    public static AnalogSample Analog(DbDataReader r) =>
        new(r.GetInt32(0), UnixMs.ToUtc(r.GetInt64(1)), UnixMs.ToUtc(r.GetInt64(2)), r.DoubleOrNull(3), r.DoubleOrNull(4), (DataQuality)r.GetInt32(5));

    public static DigitalEvent Digital(DbDataReader r) =>
        new(r.GetInt32(0), UnixMs.ToUtc(r.GetInt64(1)), UnixMs.ToUtc(r.GetInt64(2)), r.IsDBNull(3) ? null : r.GetInt32(3) != 0, (DataQuality)r.GetInt32(4));

    public static string FilterSql(QualityFilter filter, string column) => filter switch
    {
        QualityFilter.GoodOnly => $" AND {column} = 0",
        QualityFilter.ProblemsOnly => $" AND {column} <> 0",
        _ => ""
    };

    public static double? DoubleOrNull(this DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDouble(i);
    public static long? LongOrNull(this DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
    public static DateTime? UtcOrNull(this DbDataReader r, int i) => r.IsDBNull(i) ? null : UnixMs.ToUtc(r.GetInt64(i));
}
