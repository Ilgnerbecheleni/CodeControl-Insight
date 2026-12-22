using System.Data.Common;
using System.Runtime.CompilerServices;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.History;
using CodeControl.Insight.Persistence.Local;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeControl.Insight.Persistence.External;

/// <summary>Acesso ao banco externo: teste, estrutura, gravação em lote e leitura.</summary>
internal sealed class ExternalDatabase
{
    private const int RowsPerCommand = 100;

    public async Task<ConnectionTestResult> TestAsync(ExternalDatabaseSettings settings, string password, CancellationToken ct)
    {
        var dialect = ExternalDialect.For(settings.Kind);
        try
        {
            // O Task.Run isola a interface de drivers que fazem parte da abertura de forma síncrona.
            return await Task.Run(async () =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds + 2));
                await using var connection = dialect.Create(settings, password);
                await connection.OpenAsync(timeout.Token);
                return new ConnectionTestResult(true, $"Conexão realizada. Servidor versão {connection.ServerVersion}.");
            }, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return dialect.Translate(ex);
        }
    }

    public async Task<IReadOnlyList<string>> FindMissingTablesAsync(ExternalDatabaseSettings settings, string password, CancellationToken ct)
    {
        var dialect = ExternalDialect.For(settings.Kind);
        await using var connection = await OpenAsync(dialect, settings, password, ct);
        return [.. (await MissingAsync(dialect, connection, ct)).Select(t => t.Name)];
    }

    /// <summary>Cria somente as tabelas ausentes. Nenhuma tabela existente é alterada ou apagada.</summary>
    public async Task CreateSchemaAsync(ExternalDatabaseSettings settings, string password, CancellationToken ct)
    {
        var dialect = ExternalDialect.For(settings.Kind);
        await using var connection = await OpenAsync(dialect, settings, password, ct);
        try
        {
            foreach (var table in await MissingAsync(dialect, connection, ct))
            {
                await using var command = connection.CreateCommand();
                command.CommandText = dialect.CreateSql(table);
                await command.ExecuteNonQueryAsync(ct);
            }
        }
        catch (DbException ex)
        {
            throw new DomainException(dialect.Translate(ex).Message);
        }
    }

    private static async Task<IReadOnlyList<ExternalTable>> MissingAsync(ExternalDialect dialect, DbConnection connection, CancellationToken ct)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        command.CommandText = dialect.ExistsSql;
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) existing.Add(reader.GetString(0));
        return [.. ExternalTable.All.Where(t => !existing.Contains(t.Name))];
    }

    private static async Task<DbConnection> OpenAsync(ExternalDialect dialect, ExternalDatabaseSettings settings, string password, CancellationToken ct)
    {
        var connection = dialect.Create(settings, password);
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await connection.DisposeAsync();
            var result = dialect.Translate(ex);
            throw new DomainException($"{result.Message} {result.Hint}".Trim());
        }
    }

    public async Task WriteAsync(ExternalDatabaseSettings settings, string password, IReadOnlyDictionary<ExternalTable, List<object?[]>> data, CancellationToken ct)
    {
        var dialect = ExternalDialect.For(settings.Kind);
        await using var connection = await OpenAsync(dialect, settings, password, ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        foreach (var (table, rows) in data)
        {
            foreach (var chunk in rows.Chunk(RowsPerCommand))
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                var index = 0;
                var texts = new List<string>(chunk.Length);
                foreach (var row in chunk)
                {
                    var names = new string[row.Length];
                    for (var i = 0; i < row.Length; i++)
                    {
                        var parameter = command.CreateParameter();
                        parameter.ParameterName = names[i] = $"@p{index++}";
                        if (table.Columns[i].Type != System.Data.DbType.DateTime) parameter.DbType = table.Columns[i].Type;
                        parameter.Value = row[i] ?? DBNull.Value;
                        command.Parameters.Add(parameter);
                    }
                    texts.Add($"({string.Join(", ", names)})");
                }
                command.CommandText = dialect.UpsertSql(table, texts);
                await command.ExecuteNonQueryAsync(ct);
            }
        }
        await transaction.CommitAsync(ct);
    }

    public async IAsyncEnumerable<DbDataReader> ReadAsync(ExternalDatabaseSettings settings, string password, Func<ExternalDialect, string> sql,
        (string Name, object Value)[] arguments, [EnumeratorCancellation] CancellationToken ct)
    {
        var dialect = ExternalDialect.For(settings.Kind);
        await using var connection = await OpenAsync(dialect, settings, password, ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql(dialect);
        foreach (var (name, value) in arguments)
        {
            var parameter = command.CreateParameter();
            (parameter.ParameterName, parameter.Value) = (name, value);
            command.Parameters.Add(parameter);
        }
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) yield return reader;
    }
}

/// <summary>
/// Leva a fila local para o banco externo. A linha só sai da fila depois do commit no destino, e a chave
/// do destino torna o reenvio inofensivo.
/// </summary>
internal sealed class SyncWorker(
    LocalDatabase local, ExternalDatabase external, IDeviceRepository devices, ISettingsStore settings, ISecretProtector secrets,
    TimeProvider clock, ILogger<SyncWorker> logger) : BackgroundService, IExternalDatabaseService
{
    private const int BatchSize = 1_000;
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(1);
    private volatile SyncStatus _status = new(false, 0, false, null, null);

    public SyncStatus Status => _status;

    public Task<ConnectionTestResult> TestAsync(ExternalDatabaseSettings value, string password, CancellationToken cancellationToken) => external.TestAsync(value, password, cancellationToken);
    public Task<IReadOnlyList<string>> FindMissingTablesAsync(ExternalDatabaseSettings value, string password, CancellationToken cancellationToken) => external.FindMissingTablesAsync(value, password, cancellationToken);
    public Task CreateSchemaAsync(ExternalDatabaseSettings value, string password, CancellationToken cancellationToken) => external.CreateSchemaAsync(value, password, cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = Idle;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var more = await SyncOnceAsync(stoppingToken);
                delay = more ? TimeSpan.FromMilliseconds(50) : Idle;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                delay = TimeSpan.FromSeconds(Math.Min(MaxBackoff.TotalSeconds, Math.Max(Idle.TotalSeconds, delay.TotalSeconds * 2)));
                logger.LogWarning(ex, "Banco externo indisponível; nova tentativa em {Delay}", delay);
                _status = _status with { Connected = false, Error = ex is DomainException ? ex.Message : ExternalDialect.For(settings.Get<ExternalDatabaseSettings>().Kind).Translate(ex).Message };
            }

            try
            {
                await Task.Delay(delay, clock, stoppingToken);
            }
            catch (OperationCanceledException) { }
        }
    }

    /// <summary>Envia um lote. Devolve verdadeiro quando ainda há registros esperando.</summary>
    internal async Task<bool> SyncOnceAsync(CancellationToken ct)
    {
        var target = settings.Get<ExternalDatabaseSettings>();
        var pending = await CountAsync(ct);
        if (target.Destination == HistoryDestination.LocalOnly)
        {
            _status = new(false, pending, false, null, _status.LastSyncUtc);
            return false;
        }
        _status = _status with { Enabled = true, Pending = pending };
        if (pending == 0 && _status is { Connected: true }) return false;

        var installation = settings.Get<InstallationSettings>().InstallationId;
        var (data, lastId, count) = await ReadBatchAsync(installation, ct);
        data[ExternalTable.Variables] = [.. (await devices.ListAsync(ct)).SelectMany(d => d.Variables.Select(v => new object?[]
        {
            installation, v.Id, d.Name, d.Location, d.HardwareId, v.Channel, v.Name, v.Type.ToString(), v.Unit, v.Digital?.Mode == DigitalMode.Counter ? v.Digital.Factor : 1.0
        }))];
        await external.WriteAsync(target, secrets.Unprotect(target.PasswordProtected) ?? "", data, ct);

        if (count > 0)
        {
            await using var connection = await local.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM SyncOutbox WHERE Id <= $id";
            command.Parameters.AddWithValue("$id", lastId);
            await command.ExecuteNonQueryAsync(ct);
        }
        _status = new(true, Math.Max(0, pending - count), true, null, clock.GetUtcNow().UtcDateTime);
        return pending > count;
    }

    private async Task<long> CountAsync(CancellationToken ct)
    {
        await using var connection = await local.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM SyncOutbox";
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }

    private async Task<(Dictionary<ExternalTable, List<object?[]>> Data, long LastId, int Count)> ReadBatchAsync(string installation, CancellationToken ct)
    {
        // Um mesmo bloco de 15 minutos aparece várias vezes na fila; só o estado mais recente interessa.
        var rows = new Dictionary<(int Kind, int Variable, long Time), object?[]>();
        long lastId = 0;
        var count = 0;
        await using var connection = await local.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM SyncOutbox ORDER BY Id LIMIT $take";
        command.Parameters.AddWithValue("$take", BatchSize);
        await using var r = await command.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            lastId = r.GetInt64(0);
            count++;
            var (kind, variable, time) = (r.GetInt32(1), r.GetInt32(2), r.GetInt64(3));
            object?[] common = [installation, variable, time];
            rows[(kind, variable, time)] = kind switch
            {
                0 => [.. common, r.GetInt64(4), UnixMs.ToUtc(time), r.DoubleOrNull(5), r.DoubleOrNull(6), r.GetInt32(7)],
                1 => [.. common, r.GetInt64(4), UnixMs.ToUtc(time), r.IsDBNull(6) ? null : (int)r.GetDouble(6), r.GetInt32(7)],
                _ => [.. common, UnixMs.ToUtc(time), r.GetInt64(8), r.GetDouble(9), r.GetDouble(10), r.GetInt64(11)]
            };
        }
        List<object?[]> Of(int kind) => [.. rows.Where(x => x.Key.Kind == kind).Select(x => x.Value)];
        return (new() { [ExternalTable.Analog] = Of(0), [ExternalTable.Digital] = Of(1), [ExternalTable.Periods] = Of(2) }, lastId, count);
    }
}

/// <summary>Direciona as consultas para o banco que guarda o histórico conforme o modo configurado.</summary>
internal sealed class HistoryReaderRouter(HistoryStore local, ExternalDatabase external, ISettingsStore settings, ISecretProtector secrets) : IHistoryReader
{
    private const string AnalogColumns = "variable_id, source_ms, received_ms, raw_value, value, quality";
    private const string DigitalColumns = "variable_id, source_ms, received_ms, state, quality";
    private const string Where = "installation_id = @i AND variable_id = @v AND source_ms >= @from AND source_ms <= @to";

    private bool UseExternal => settings.Get<ExternalDatabaseSettings>().Destination == HistoryDestination.ExternalOnly;

    public Task<IReadOnlyList<PeriodTotal>> ReadPeriodsAsync(IReadOnlyCollection<int> variableIds, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken) =>
        local.ReadPeriodsAsync(variableIds, fromUtc, toUtc, cancellationToken);

    public IAsyncEnumerable<AnalogSample> StreamAnalogAsync(int variableId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken) => UseExternal
        ? ReadAsync(_ => $"SELECT {AnalogColumns} FROM insight_analog_samples WHERE {Where} ORDER BY source_ms", Range(variableId, fromUtc, toUtc), HistoryMapper.Analog, cancellationToken)
        : local.StreamAnalogAsync(variableId, fromUtc, toUtc, cancellationToken);

    public IAsyncEnumerable<DigitalEvent> StreamDigitalAsync(int variableId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken) => UseExternal
        ? ReadAsync(_ => $"SELECT {DigitalColumns} FROM insight_digital_events WHERE {Where} ORDER BY source_ms", Range(variableId, fromUtc, toUtc), HistoryMapper.Digital, cancellationToken)
        : local.StreamDigitalAsync(variableId, fromUtc, toUtc, cancellationToken);

    public async Task<DigitalEvent?> FindDigitalBeforeAsync(int variableId, DateTime utc, CancellationToken cancellationToken)
    {
        if (!UseExternal) return await local.FindDigitalBeforeAsync(variableId, utc, cancellationToken);
        var page = ReadAsync(d => $"SELECT {DigitalColumns} FROM insight_digital_events WHERE {Where} ORDER BY source_ms DESC {d.Page("@skip", "@take")}",
            Paged(variableId, DateTime.UnixEpoch, utc.AddMilliseconds(-1), 0, 1), HistoryMapper.Digital, cancellationToken);
        return await page.FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AnalogSample>> ReadAnalogPageAsync(int variableId, DateTime fromUtc, DateTime toUtc, QualityFilter filter, int skip, int take, CancellationToken cancellationToken) => UseExternal
        ? await ReadAsync(d => $"SELECT {AnalogColumns} FROM insight_analog_samples WHERE {Where}{HistoryMapper.FilterSql(filter, "quality")} ORDER BY source_ms DESC {d.Page("@skip", "@take")}",
            Paged(variableId, fromUtc, toUtc, skip, take), HistoryMapper.Analog, cancellationToken).ToListAsync(cancellationToken)
        : await local.ReadAnalogPageAsync(variableId, fromUtc, toUtc, filter, skip, take, cancellationToken);

    public async Task<IReadOnlyList<DigitalEvent>> ReadDigitalPageAsync(int variableId, DateTime fromUtc, DateTime toUtc, QualityFilter filter, int skip, int take, CancellationToken cancellationToken) => UseExternal
        ? await ReadAsync(d => $"SELECT {DigitalColumns} FROM insight_digital_events WHERE {Where}{HistoryMapper.FilterSql(filter, "quality")} ORDER BY source_ms DESC {d.Page("@skip", "@take")}",
            Paged(variableId, fromUtc, toUtc, skip, take), HistoryMapper.Digital, cancellationToken).ToListAsync(cancellationToken)
        : await local.ReadDigitalPageAsync(variableId, fromUtc, toUtc, filter, skip, take, cancellationToken);

    private async IAsyncEnumerable<T> ReadAsync<T>(Func<ExternalDialect, string> sql, (string, object)[] arguments, Func<DbDataReader, T> map, [EnumeratorCancellation] CancellationToken ct)
    {
        var target = settings.Get<ExternalDatabaseSettings>();
        await foreach (var row in external.ReadAsync(target, secrets.Unprotect(target.PasswordProtected) ?? "", sql, arguments, ct)) yield return map(row);
    }

    private (string, object)[] Range(int variableId, DateTime from, DateTime to) =>
        [("@i", settings.Get<InstallationSettings>().InstallationId), ("@v", variableId), ("@from", UnixMs.From(from)), ("@to", UnixMs.From(to))];

    private (string, object)[] Paged(int variableId, DateTime from, DateTime to, int skip, int take) => [.. Range(variableId, from, to), ("@skip", skip), ("@take", take)];
}
