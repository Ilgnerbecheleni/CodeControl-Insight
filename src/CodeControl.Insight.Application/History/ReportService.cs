using System.Runtime.CompilerServices;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Application.History;

public enum ReportKind
{
    /// <summary>Exportação dos registros exatamente como foram gravados.</summary>
    Records,
    Production,
    Temperature,
    Level,
    Operation,
    Counting
}

public enum ExportFormat
{
    Csv,
    Excel,
    Pdf
}

public sealed record ReportSource(Device Device, Variable Variable)
{
    public string Label => $"{Device.Name} · {Variable.Name}";
}

public sealed record ReportSummary(string Label, string Value);

/// <summary>Relatório independente do formato. As linhas são geradas sob demanda.</summary>
public sealed record ReportDocument(string Title, string Period, IReadOnlyList<string> Columns, IAsyncEnumerable<object?[]> Rows)
{
    public IReadOnlyList<ReportSummary> Summary { get; init; } = [];
    public string GeneratedBy { get; init; } = "";
    public DateTime GeneratedAt { get; init; }

    /// <summary>Gráfico já renderizado pela interface, usado somente no PDF.</summary>
    public byte[]? ChartPng { get; init; }
}

public interface IReportExporter
{
    Task ExportAsync(ReportDocument report, ExportFormat format, string path, CancellationToken cancellationToken);
}

public sealed class ReportService(HistoryService history, IReportExporter exporter, ILicenseService license, ISession session, IAuditLog audit, TimeProvider clock)
{
    public static bool Accepts(ReportKind kind, Variable variable) => kind switch
    {
        ReportKind.Records => true,
        ReportKind.Production or ReportKind.Counting => variable.Type == VariableType.Counter,
        ReportKind.Temperature => variable.Analog?.Quantity == "Temperatura",
        ReportKind.Level => variable.Analog?.Quantity is "Nível" or "Volume",
        _ => variable.Type is VariableType.HourMeter
    };

    public async Task ExportAsync(ReportKind kind, IReadOnlyList<ReportSource> sources, DateTime fromUtc, DateTime toUtc, QualityFilter filter,
        ExportFormat format, string path, byte[]? chartPng, CancellationToken ct = default)
    {
        session.Require(Domain.Security.Permission.View);
        if (!license.Limits.Reports) throw new DomainException("Relatórios não fazem parte da sua licença.");
        if (sources.Count == 0) throw new DomainException("Escolha pelo menos uma variável.");
        var accepted = sources.Where(s => Accepts(kind, s.Variable)).ToList();
        if (accepted.Count == 0) throw new DomainException(Requirement(kind));

        var report = await BuildAsync(kind, accepted, fromUtc, toUtc, filter, ct);
        await exporter.ExportAsync(report with
        {
            ChartPng = chartPng,
            GeneratedBy = session.Current?.DisplayName ?? "",
            GeneratedAt = clock.GetLocalNow().DateTime
        }, format, path, ct);
        await audit.WriteAsync("Relatório exportado", $"{report.Title} ({format})", ct);
    }

    public async Task<ReportDocument> BuildAsync(ReportKind kind, IReadOnlyList<ReportSource> sources, DateTime fromUtc, DateTime toUtc, QualityFilter filter, CancellationToken ct)
    {
        var period = $"{Local(fromUtc):dd/MM/yyyy HH:mm} a {Local(toUtc):dd/MM/yyyy HH:mm}";
        return kind switch
        {
            ReportKind.Production => new("Relatório de produção", period,
                ["Turno", "Variável", "Produzido", "Unidade", "Pulsos"], PeriodRows(sources, fromUtc, toUtc, PeriodGrouping.Shift, CounterRow, ct))
            { Summary = await CounterSummaryAsync(sources, fromUtc, toUtc, ct) },
            ReportKind.Counting => new("Relatório de contagem", period,
                ["Hora", "Variável", "Quantidade", "Unidade", "Pulsos"], PeriodRows(sources, fromUtc, toUtc, PeriodGrouping.Hour, CounterRow, ct))
            { Summary = await CounterSummaryAsync(sources, fromUtc, toUtc, ct) },
            ReportKind.Operation => new("Relatório de funcionamento", period,
                ["Dia", "Variável", "Tempo ligado", "Tempo desligado", "Partidas", "Disponibilidade (%)"], PeriodRows(sources, fromUtc, toUtc, PeriodGrouping.Day, OperationRow, ct))
            { Summary = await OperationSummaryAsync(sources, fromUtc, toUtc, ct) },
            ReportKind.Temperature or ReportKind.Level => new(kind == ReportKind.Level ? "Relatório de nível" : "Relatório de temperatura", period,
                ["Dia", "Variável", "Mínimo", "Média", "Máximo", "Unidade", "Registros"], AnalogRows(sources, fromUtc, toUtc, filter, ct))
            { Summary = await AnalogSummaryAsync(sources, fromUtc, toUtc, filter, ct) },
            _ => new("Registros do histórico", period,
                ["Data e hora", "Dispositivo", "Variável", "Valor", "Unidade", "Valor bruto", "Qualidade"], RecordRows(sources, fromUtc, toUtc, filter, ct))
        };
    }

    private async IAsyncEnumerable<object?[]> RecordRows(IReadOnlyList<ReportSource> sources, DateTime from, DateTime to, QualityFilter filter, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var (device, variable) in sources)
            await foreach (var row in history.StreamRowsAsync(variable, from, to, filter, ct))
                yield return
                [
                    Local(row.Utc), device.Name, variable.Name,
                    row.State is { } state ? state ? variable.Digital!.ActiveText : variable.Digital!.InactiveText : row.Value,
                    variable.Unit, row.Raw, row.Quality.ToDisplay()
                ];
    }

    private async IAsyncEnumerable<object?[]> PeriodRows(IReadOnlyList<ReportSource> sources, DateTime from, DateTime to, PeriodGrouping grouping,
        Func<ReportSource, PeriodPoint, object?[]> map, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var source in sources)
            foreach (var point in await history.GetPeriodsAsync(source.Variable, from, to, grouping, ct))
                yield return map(source, point);
    }

    private static object?[] CounterRow(ReportSource s, PeriodPoint p) =>
        [p.Label, s.Label, p.Total.Pulses * s.Variable.Digital!.Factor, s.Variable.Unit, p.Total.Pulses];

    private static object?[] OperationRow(ReportSource s, PeriodPoint p) =>
        [p.Label, s.Label, TimeSpan.FromSeconds(p.Total.RunSeconds), TimeSpan.FromSeconds(p.Total.OffSeconds), p.Total.Starts, Availability(p.Total.RunSeconds, p.Total.OffSeconds)];

    private async IAsyncEnumerable<object?[]> AnalogRows(IReadOnlyList<ReportSource> sources, DateTime from, DateTime to, QualityFilter filter, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var source in sources)
        {
            DateTime? day = null;
            double min = 0, max = 0, sum = 0;
            long count = 0;
            await foreach (var row in history.StreamRowsAsync(source.Variable, from, to, filter, ct))
            {
                if (row.Value is not { } value || !row.Quality.IsUsable()) continue;
                var date = Local(row.Utc).Date;
                if (day != date)
                {
                    if (count > 0) yield return Row();
                    (day, min, max, sum, count) = (date, value, value, 0, 0);
                }
                min = Math.Min(min, value);
                max = Math.Max(max, value);
                sum += value;
                count++;
            }
            if (count > 0) yield return Row();

            object?[] Row() =>
            [
                $"{day:dd/MM/yyyy}", source.Label, Round(min), Round(sum / count), Round(max), source.Variable.Unit, count
            ];
            double Round(double x) => Math.Round(x, source.Variable.Analog!.Decimals);
        }
    }

    private async Task<IReadOnlyList<ReportSummary>> CounterSummaryAsync(IReadOnlyList<ReportSource> sources, DateTime from, DateTime to, CancellationToken ct)
    {
        var result = new List<ReportSummary>();
        foreach (var s in sources)
            result.Add(new(s.Label, $"{(await history.GetSeriesAsync(s.Variable, from, to, ct: ct)).Stats.Total ?? 0:N0} {s.Variable.Unit}".Trim()));
        return result;
    }

    private async Task<IReadOnlyList<ReportSummary>> OperationSummaryAsync(IReadOnlyList<ReportSource> sources, DateTime from, DateTime to, CancellationToken ct)
    {
        var result = new List<ReportSummary>();
        foreach (var s in sources)
        {
            var stats = (await history.GetSeriesAsync(s.Variable, from, to, ct: ct)).Stats;
            result.Add(new(s.Label, $"{stats.ActiveTime?.TotalHours ?? 0:N1} h ligado, {stats.Events} partidas"));
        }
        return result;
    }

    private async Task<IReadOnlyList<ReportSummary>> AnalogSummaryAsync(IReadOnlyList<ReportSource> sources, DateTime from, DateTime to, QualityFilter filter, CancellationToken ct)
    {
        var result = new List<ReportSummary>();
        foreach (var s in sources)
        {
            var stats = (await history.GetSeriesAsync(s.Variable, from, to, filter, ct)).Stats;
            var format = "N" + s.Variable.Analog!.Decimals;
            result.Add(new(s.Label, stats.Average is null
                ? "Sem registros"
                : $"mín. {stats.Minimum!.Value.ToString(format)} · méd. {stats.Average.Value.ToString(format)} · máx. {stats.Maximum!.Value.ToString(format)} {s.Variable.Unit}"));
        }
        return result;
    }

    private DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, clock.LocalTimeZone);

    private static double? Availability(double run, double off) => run + off > 0 ? Math.Round(run / (run + off) * 100, 1) : null;

    private static string Requirement(ReportKind kind) => kind switch
    {
        ReportKind.Production or ReportKind.Counting => "Este relatório usa entradas digitais no modo Contador.",
        ReportKind.Temperature => "Este relatório usa entradas analógicas com a grandeza Temperatura.",
        ReportKind.Level => "Este relatório usa entradas analógicas com a grandeza Nível ou Volume.",
        _ => "Este relatório usa entradas digitais no modo Horímetro."
    };
}
