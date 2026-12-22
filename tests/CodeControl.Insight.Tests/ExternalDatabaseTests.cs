using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.History;

namespace CodeControl.Insight.Tests;

/// <summary>
/// Executa contra servidores reais. Defina INSIGHT_TEST_POSTGRES, INSIGHT_TEST_MYSQL ou INSIGHT_TEST_SQLSERVER
/// no formato <c>host;porta;banco;usuário;senha</c>. Sem a variável, o teste é ignorado.
/// </summary>
public sealed class ExternalDatabaseTheory : TheoryAttribute
{
    public ExternalDatabaseTheory()
    {
        if (!Enum.GetValues<ExternalDatabaseKind>().Any(k => ExternalDatabaseTests.Settings(k) is not null)) Skip = "Nenhum banco externo configurado para teste.";
    }
}

public class ExternalDatabaseTests
{
    public static TheoryData<ExternalDatabaseKind> Kinds => [.. Enum.GetValues<ExternalDatabaseKind>().Where(k => Settings(k) is not null).DefaultIfEmpty()];

    internal static (ExternalDatabaseSettings Settings, string Password)? Settings(ExternalDatabaseKind kind)
    {
        var parts = Environment.GetEnvironmentVariable($"INSIGHT_TEST_{kind.ToString().ToUpperInvariant().Replace("POSTGRESQL", "POSTGRES")}")?.Split(';');
        return parts is not { Length: 5 } ? null : (new ExternalDatabaseSettings
        {
            Kind = kind, Server = parts[0], Port = int.Parse(parts[1]), Database = parts[2], UserName = parts[3], Encrypt = kind == ExternalDatabaseKind.SqlServer, TrustServerCertificate = true
        }, parts[4]);
    }

    [ExternalDatabaseTheory]
    [MemberData(nameof(Kinds))]
    public async Task Sincroniza_sem_duplicar_e_consulta_no_destino(ExternalDatabaseKind kind)
    {
        var (settings, password) = Settings(kind)!.Value;
        await using var app = await TestHost.StartAsync();
        var external = app.Get<IExternalDatabaseService>();
        Assert.True((await external.TestAsync(settings, password, default)).Success);
        Assert.Equal("Usuário ou senha recusados pelo banco.", (await external.TestAsync(settings, "senha-errada", default)).Message);
        await external.CreateSchemaAsync(settings, password, default);
        Assert.Empty(await external.FindMissingTablesAsync(settings, password, default));
        await external.CreateSchemaAsync(settings, password, default);

        await app.AddPairedAsync("CC-AQ-0001");
        await app.Get<ConfigurationService>().SaveExternalDatabaseAsync(settings with { Destination = HistoryDestination.ExternalOnly }, password);
        var start = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var batch = new HistoryBatch
        {
            Analog = [.. Enumerable.Range(0, 1500).Select(i => new AnalogSample(1, start.AddSeconds(i), start.AddSeconds(i), i == 3 ? null : 12, i == 3 ? null : i, i == 3 ? DataQuality.Offline : DataQuality.Good))],
            Digital = [new(5, start, start, true, DataQuality.Good), new(5, start.AddSeconds(9), start, null, DataQuality.Offline)],
            Periods = [new(5, start) { Pulses = 3 }]
        };
        var store = app.Get<IHistoryStore>();
        await store.WriteAsync([batch], HistoryDestination.ExternalOnly, default);
        await store.WriteAsync([batch with { Periods = [new(5, start) { Pulses = 9 }] }], HistoryDestination.ExternalOnly, default);
        await TestHost.Until(() => external.Status is { Connected: true, Pending: 0, LastSyncUtc: not null }, 30);

        var reader = app.Get<IHistoryReader>();
        var rows = await reader.StreamAnalogAsync(1, start, start.AddHours(1), default).ToListAsync();
        Assert.Equal(1500, rows.Count);
        Assert.Null(rows[3].Value);
        Assert.Equal([1499.0, 1498.0], (await reader.ReadAnalogPageAsync(1, start, start.AddHours(1), QualityFilter.GoodOnly, 0, 2, default)).Select(r => r.Value));
        Assert.Null((await reader.FindDigitalBeforeAsync(5, start.AddMinutes(1), default))!.State);
        Assert.Equal(0, (await app.Get<IDatabaseMaintenance>().GetInfoAsync(default)).Records - 1); // só o total de 15 minutos fica local
    }

    [Fact]
    public async Task Banco_indisponivel_mantem_a_fila_local()
    {
        await using var app = await TestHost.StartAsync();
        await app.Get<ConfigurationService>().SaveExternalDatabaseAsync(new ExternalDatabaseSettings
        {
            Destination = HistoryDestination.LocalAndExternal, Kind = ExternalDatabaseKind.PostgreSql, Server = "127.0.0.1", Port = TestHost.FreePort(), Database = "x", UserName = "x", TimeoutSeconds = 2
        }, "x");
        var now = DateTime.UtcNow;
        await app.Get<IHistoryStore>().WriteAsync([new() { Analog = [new(1, now, now, 12, 12, DataQuality.Good)] }], HistoryDestination.LocalAndExternal, default);
        await TestHost.Until(() => app.Get<IExternalDatabaseService>().Status is { Pending: 1, Connected: false, Error: not null });
        Assert.Single(await app.Get<IHistoryReader>().StreamAnalogAsync(1, now.AddMinutes(-1), now.AddMinutes(1), default).ToListAsync());
    }
}
