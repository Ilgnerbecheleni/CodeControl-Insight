using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.Security;

namespace CodeControl.Insight.Desktop.Mvvm;

/// <summary>Item de lista de escolha: o valor usado pelo código e o texto lido pela pessoa.</summary>
public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Listas fixas usadas nos formulários.</summary>
public static class Options
{
    public static IReadOnlyList<string> Quantities { get; } = [.. QuantityCatalog.Units.Keys];
    public static IReadOnlyList<int> Decimals { get; } = [0, 1, 2, 3, 4, 5, 6];
    public static IReadOnlyList<string> Colors { get; } = ["#0F766E", "#14B8A6", "#2F6FDE", "#6D5BD0", "#64748B", "#D97706", "#DC2626", "#4D7C0F"];

    public static IReadOnlyList<Option<StorageMode>> StorageModes { get; } =
    [
        new(StorageMode.Interval, "Em intervalos fixos"),
        new(StorageMode.OnChange, "Sempre que o valor mudar"),
        new(StorageMode.Deadband, "Quando variar mais que um mínimo")
    ];

    public static IReadOnlyList<Option<CountEdge>> Edges { get; } =
    [
        new(CountEdge.Rising, "Quando a entrada aciona"),
        new(CountEdge.Falling, "Quando a entrada desaciona"),
        new(CountEdge.Both, "Nos dois momentos")
    ];

    public static IReadOnlyList<Option<AlarmPriority>> Priorities { get; } =
        [new(AlarmPriority.High, "Alta"), new(AlarmPriority.Medium, "Média"), new(AlarmPriority.Low, "Baixa")];

    public static IReadOnlyList<Option<AlarmType>> AlarmTypes { get; } =
    [
        new(Domain.Alarms.AlarmType.AboveLimit, "Valor acima do limite"),
        new(Domain.Alarms.AlarmType.BelowLimit, "Valor abaixo do limite"),
        new(Domain.Alarms.AlarmType.StateChange, "Mudança de estado"),
        new(Domain.Alarms.AlarmType.DeviceOffline, "Dispositivo offline"),
        new(Domain.Alarms.AlarmType.NoUpdate, "Falta de atualização"),
        new(Domain.Alarms.AlarmType.GoalReached, "Meta de contagem atingida"),
        new(Domain.Alarms.AlarmType.CounterAbove, "Contador acima de um valor"),
        new(Domain.Alarms.AlarmType.Maintenance, "Manutenção por horímetro")
    ];

    public static IReadOnlyList<Option<UserRole>> Roles { get; } =
    [
        new(UserRole.Administrator, "Administrador: acesso completo"),
        new(UserRole.Operator, "Operador: acompanha e reconhece alarmes"),
        new(UserRole.Viewer, "Visualizador: somente consulta")
    ];

    public static IReadOnlyList<Option<ExternalDatabaseKind>> Databases { get; } =
        [new(ExternalDatabaseKind.SqlServer, "SQL Server"), new(ExternalDatabaseKind.MySql, "MySQL ou MariaDB"), new(ExternalDatabaseKind.PostgreSql, "PostgreSQL")];

    public static IReadOnlyList<Option<HistoryDestination>> Destinations { get; } =
    [
        new(HistoryDestination.LocalOnly, "Somente neste computador (SQLite)"),
        new(HistoryDestination.LocalAndExternal, "Neste computador e no banco externo"),
        new(HistoryDestination.ExternalOnly, "Somente no banco externo")
    ];

    public static string Priority(AlarmPriority value) => Priorities.First(o => o.Value == value).Label;
    public static string AlarmType(AlarmType value) => AlarmTypes.First(o => o.Value == value).Label;
}
