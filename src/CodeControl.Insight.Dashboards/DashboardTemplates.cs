using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Dashboards;

/// <summary>Variável pedida por um modelo. O usuário escolhe qual variável real ocupa cada posição.</summary>
public sealed record TemplateSlot(string Key, string Label, VariableType Type, string? PreferredQuantity = null)
{
    public bool Accepts(Variable variable) => variable.Type == Type;
}

public sealed record DashboardTemplate(
    string Key,
    string Name,
    string Description,
    IReadOnlyList<TemplateSlot> Slots,
    Func<IReadOnlyDictionary<string, Variable>, IReadOnlyList<Widget>> Build)
{
    /// <summary>Sugere variáveis para as posições, preferindo a grandeza esperada e sem repetir.</summary>
    public IReadOnlyDictionary<string, Variable> Suggest(IEnumerable<Variable> available)
    {
        var free = available.Where(v => v.IsEnabled).ToList();
        var result = new Dictionary<string, Variable>();
        foreach (var slot in Slots)
        {
            var match = free.Where(slot.Accepts)
                .OrderByDescending(v => slot.PreferredQuantity is not null && v.Analog?.Quantity == slot.PreferredQuantity)
                .FirstOrDefault();
            if (match is null) continue;
            result[slot.Key] = match;
            free.Remove(match);
        }
        return result;
    }
}

public static class DashboardTemplates
{
    private const string Amber = "#D97706";
    private const string Teal = "#0F766E";

    public static readonly IReadOnlyList<DashboardTemplate> Items =
    [
        new("generic", "Dashboard genérico", "Valor atual, estado e tendência",
            [new("a1", "Primeira analógica", VariableType.Analog), new("a2", "Segunda analógica", VariableType.Analog), new("d1", "Estado", VariableType.Discrete)],
            v => new Builder(v)
                .Add(WidgetType.NumericValue, 0, 0, 8, 4, "a1").Add(WidgetType.NumericValue, 8, 0, 8, 4, "a2").Add(WidgetType.DigitalState, 16, 0, 8, 4, "d1")
                .Add(WidgetType.LineChart, 0, 4, 16, 9, "a1", "a2").Add(WidgetType.AlarmList, 16, 4, 8, 9).Build()),

        new("temperature", "Monitoramento de temperatura", "Termômetros, tendência e alarmes",
            [new("t1", "Temperatura 1", VariableType.Analog, "Temperatura"), new("t2", "Temperatura 2", VariableType.Analog, "Temperatura")],
            v => new Builder(v)
                .Add(WidgetType.Thermometer, 0, 0, 5, 9, "t1").Add(WidgetType.Thermometer, 5, 0, 5, 9, "t2")
                .Add(WidgetType.LineChart, 10, 0, 14, 9, "t1", "t2").Add(WidgetType.AlarmList, 0, 9, 24, 5).Build()),

        new("tanks", "Monitoramento de reservatórios", "Nível, tendência e bomba de abastecimento",
            [new("l1", "Nível do reservatório 1", VariableType.Analog, "Nível"), new("l2", "Nível do reservatório 2", VariableType.Analog, "Nível"), new("p1", "Bomba", VariableType.Discrete)],
            v => new Builder(v)
                .Add(WidgetType.Tank, 0, 0, 5, 9, "l1").Add(WidgetType.Tank, 5, 0, 5, 9, "l2").Add(WidgetType.LineChart, 10, 0, 14, 9, "l1", "l2")
                .Add(WidgetType.DigitalState, 0, 9, 10, 4, "p1").Add(WidgetType.AlarmList, 10, 9, 14, 4).Build()),

        new("production", "Contagem de produção", "Meta do dia, produção por hora e total",
            [new("c1", "Contador de produção", VariableType.Counter), new("m1", "Horímetro da máquina", VariableType.HourMeter)],
            v => new Builder(v)
                .Add(WidgetType.GoalProgress, 0, 0, 8, 6, "c1").Add(WidgetType.Counter, 8, 0, 8, 6, "c1").Add(WidgetType.HourMeter, 16, 0, 8, 6, "m1")
                .Add(WidgetType.ProductionChart, 0, 6, 24, 8, "c1").Build()),

        new("machines", "Monitoramento de máquinas", "Funcionamento, disponibilidade e carga",
            [new("m1", "Horímetro 1", VariableType.HourMeter), new("m2", "Horímetro 2", VariableType.HourMeter), new("a1", "Corrente ou carga", VariableType.Analog, "Corrente")],
            v => new Builder(v)
                .Add(WidgetType.HourMeter, 0, 0, 6, 6, "m1").Add(WidgetType.Availability, 6, 0, 6, 6, "m1")
                .Add(WidgetType.HourMeter, 12, 0, 6, 6, "m2").Add(WidgetType.Availability, 18, 0, 6, 6, "m2")
                .Add(WidgetType.LineChart, 0, 6, 16, 8, "a1").Add(WidgetType.AlarmList, 16, 6, 8, 8).Build()),

        new("pumps", "Monitoramento de bombas", "Pressão, vazão e tempo de operação",
            [new("p1", "Pressão", VariableType.Analog, "Pressão"), new("f1", "Vazão", VariableType.Analog, "Vazão"), new("m1", "Horímetro da bomba", VariableType.HourMeter)],
            v => new Builder(v)
                .Add(WidgetType.Gauge, 0, 0, 8, 7, "p1").Add(WidgetType.Gauge, 8, 0, 8, 7, "f1").Add(WidgetType.HourMeter, 16, 0, 8, 7, "m1")
                .Add(WidgetType.LineChart, 0, 7, 16, 8, "p1", "f1").Add(WidgetType.AlarmList, 16, 7, 8, 8).Build())
    ];

    /// <summary>
    /// Monta o painel apenas com as posições preenchidas: componentes sem variável não são criados,
    /// para não deixar elementos sem função na tela.
    /// </summary>
    private sealed class Builder(IReadOnlyDictionary<string, Variable> variables)
    {
        private readonly List<Widget> _widgets = [];

        public Builder Add(WidgetType type, int x, int y, int width, int height, params string[] slots)
        {
            var bound = slots.Where(variables.ContainsKey).Select(s => variables[s]).ToList();
            if (slots.Length > 0 && bound.Count == 0) return this;
            _widgets.Add(new Widget(Guid.CreateVersion7(), type, x, y, width, height, new WidgetOptions
            {
                VariableIds = [.. bound.Select(v => v.Id)],
                Title = "",
                Color = type is WidgetType.Thermometer ? Amber : Teal,
                HistoryHours = type is WidgetType.ProductionChart or WidgetType.Availability ? 24 : 1
            }));
            return this;
        }

        public IReadOnlyList<Widget> Build() => _widgets;
    }
}
