using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Dashboards;

public enum WidgetType
{
    NumericValue,
    DigitalState,
    Gauge,
    LevelBar,
    Tank,
    Thermometer,
    Counter,
    HourMeter,
    LineChart,
    BarChart,
    ProductionChart,
    GoalProgress,
    VariableTable,
    AlarmList,
    Text,
    Separator,
    Availability
}

/// <summary>Aparência e dados de um componente. É imutável para que desfazer seja apenas voltar ao objeto anterior.</summary>
public sealed record WidgetOptions
{
    public string Title { get; init; } = "";
    public IReadOnlyList<int> VariableIds { get; init; } = [];

    /// <summary>Vazio usa a unidade configurada na variável.</summary>
    public string Unit { get; init; } = "";
    public string Color { get; init; } = "#0F766E";
    public int? Decimals { get; init; }

    /// <summary>Vazio usa a escala de engenharia da variável.</summary>
    public double? ScaleMin { get; init; }
    public double? ScaleMax { get; init; }

    /// <summary>Faixas visuais do componente. Não geram alarmes.</summary>
    public double? WarningLow { get; init; }
    public double? WarningHigh { get; init; }
    public int HistoryHours { get; init; } = 1;
    public string Text { get; init; } = "";

    public bool Equals(WidgetOptions? other) =>
        other is not null && Title == other.Title && VariableIds.SequenceEqual(other.VariableIds) && Unit == other.Unit && Color == other.Color
        && Decimals == other.Decimals && ScaleMin == other.ScaleMin && ScaleMax == other.ScaleMax && WarningLow == other.WarningLow
        && WarningHigh == other.WarningHigh && HistoryHours == other.HistoryHours && Text == other.Text;

    public override int GetHashCode() => HashCode.Combine(Title, VariableIds.Count, Unit, Color, ScaleMin, ScaleMax, HistoryHours, Text);
}

/// <summary>Componente posicionado na grade, em células.</summary>
public sealed record Widget(Guid Id, WidgetType Type, int X, int Y, int Width, int Height, WidgetOptions Options)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public bool Overlaps(Widget other) =>
        Id != other.Id && X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;
}

public sealed record WidgetDefinition(
    WidgetType Type,
    string Name,
    string Description,
    int DefaultWidth,
    int DefaultHeight,
    int MinWidth,
    int MinHeight,
    int MaxVariables,
    IReadOnlySet<VariableType> Accepts)
{
    public bool NeedsVariable => MaxVariables > 0;
    public bool IsCompatible(Variable variable) => Accepts.Contains(variable.Type);

    public bool UsesScale => Type is WidgetType.Gauge or WidgetType.LevelBar or WidgetType.Tank or WidgetType.Thermometer or WidgetType.LineChart;
    public bool UsesLimits => Type is WidgetType.NumericValue or WidgetType.Gauge or WidgetType.LevelBar or WidgetType.Tank or WidgetType.Thermometer;
    public bool UsesHistory => Type is WidgetType.LineChart or WidgetType.BarChart or WidgetType.ProductionChart or WidgetType.Availability;
    public bool UsesNumber => NeedsVariable && Type is not (WidgetType.DigitalState or WidgetType.HourMeter or WidgetType.VariableTable or WidgetType.Availability);
    public bool UsesText => Type is WidgetType.Text;
    public bool UsesColor => Type is not (WidgetType.DigitalState or WidgetType.VariableTable or WidgetType.AlarmList or WidgetType.Separator);
}

/// <summary>Componentes disponíveis e quais tipos de variável cada um aceita.</summary>
public static class WidgetCatalog
{
    private static readonly HashSet<VariableType> Analog = [VariableType.Analog];
    private static readonly HashSet<VariableType> Counter = [VariableType.Counter];
    private static readonly HashSet<VariableType> HourMeter = [VariableType.HourMeter];
    private static readonly HashSet<VariableType> States = [VariableType.Discrete, VariableType.HourMeter];
    private static readonly HashSet<VariableType> Numbers = [VariableType.Analog, VariableType.Counter, VariableType.HourMeter];
    private static readonly HashSet<VariableType> All = [.. Enum.GetValues<VariableType>()];
    private static readonly HashSet<VariableType> Trends = [VariableType.Analog, VariableType.Discrete];
    private static readonly HashSet<VariableType> None = [];

    public static readonly IReadOnlyList<WidgetDefinition> Items =
    [
        new(WidgetType.NumericValue, "Indicador numérico", "Mostra o valor atual em destaque", 6, 4, 4, 3, 1, Numbers),
        new(WidgetType.DigitalState, "Estado digital", "Mostra ligado, aberto, falha e outros estados", 6, 4, 4, 3, 1, States),
        new(WidgetType.Gauge, "Medidor circular", "Ponteiro com faixas de atenção", 6, 6, 5, 5, 1, Analog),
        new(WidgetType.LevelBar, "Barra de nível", "Barra horizontal com a posição na escala", 8, 4, 5, 3, 1, Analog),
        new(WidgetType.Tank, "Reservatório", "Tanque com o nível atual", 5, 8, 4, 6, 1, Analog),
        new(WidgetType.Thermometer, "Temperatura", "Termômetro com a escala da variável", 5, 8, 4, 6, 1, Analog),
        new(WidgetType.Counter, "Contador", "Total, produção do dia e do turno", 6, 5, 5, 4, 1, Counter),
        new(WidgetType.HourMeter, "Horímetro", "Horas de funcionamento e manutenção", 6, 5, 5, 4, 1, HourMeter),
        new(WidgetType.LineChart, "Gráfico de linhas", "Tendência de uma ou mais variáveis", 12, 8, 6, 5, 6, Trends),
        new(WidgetType.BarChart, "Gráfico de barras", "Compara o valor atual das variáveis", 10, 7, 6, 5, 8, Numbers),
        new(WidgetType.ProductionChart, "Produção por período", "Quantidade por hora ou por dia", 12, 7, 6, 5, 1, Counter),
        new(WidgetType.GoalProgress, "Meta de produção", "Progresso da meta diária", 6, 5, 5, 4, 1, Counter),
        new(WidgetType.VariableTable, "Tabela de variáveis", "Lista com valor e situação", 10, 7, 6, 4, 32, All),
        new(WidgetType.AlarmList, "Lista de alarmes", "Alarmes ativos e não reconhecidos", 10, 6, 6, 4, 0, None),
        new(WidgetType.Text, "Texto", "Título ou observação", 8, 2, 2, 1, 0, None),
        new(WidgetType.Separator, "Separador", "Linha para organizar o painel", 24, 1, 2, 1, 0, None),
        new(WidgetType.Availability, "Disponibilidade", "Percentual de tempo ligado no período", 6, 5, 5, 4, 1, HourMeter)
    ];

    public static WidgetDefinition Get(WidgetType type) => Items.First(i => i.Type == type);
}
