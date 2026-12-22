using System.Text.Json;
using System.Text.Json.Serialization;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Dashboards;

/// <summary>
/// Arquivo de importação e exportação. As variáveis são gravadas por placa e canal, porque o
/// identificador interno só tem significado no banco de origem.
/// </summary>
public static class DashboardFile
{
    private const string Format = "codecontrol-insight-dashboard";
    private const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed record Document(string? Format, int Version, string? Name, List<Item>? Widgets);
    private sealed record Item(WidgetType Type, int X, int Y, int Width, int Height, WidgetOptions? Options, List<Reference>? Variables);
    private sealed record Reference(string? HardwareId, string? Device, string? Channel);

    public static string Export(Dashboard dashboard, IReadOnlyList<Device> devices)
    {
        var references = devices.SelectMany(d => d.Variables.Select(v => (v.Id, Reference: new Reference(d.HardwareId, d.Name, v.Channel)))).ToDictionary(x => x.Id, x => x.Reference);
        var items = dashboard.Widgets.Select(w => new Item(w.Type, w.X, w.Y, w.Width, w.Height, w.Options with { VariableIds = [] },
            [.. w.Options.VariableIds.Where(references.ContainsKey).Select(id => references[id])])).ToList();
        return JsonSerializer.Serialize(new Document(Format, CurrentVersion, dashboard.Name, items), Json);
    }

    /// <summary>Devolve os componentes e quantas variáveis não foram encontradas nesta instalação.</summary>
    public static (string Name, IReadOnlyList<Widget> Widgets, int Missing) Import(string text, IReadOnlyList<Device> devices)
    {
        Document? document;
        try
        {
            document = JsonSerializer.Deserialize<Document>(text, Json);
        }
        catch (JsonException)
        {
            document = null;
        }
        if (document is not { Format: Format, Widgets: { } items }) throw new DomainException("O arquivo não é um dashboard exportado pelo CodeControl Insight.");
        if (document.Version > CurrentVersion) throw new DomainException("O arquivo foi criado por uma versão mais nova do Insight. Atualize o aplicativo.");

        var missing = 0;
        IReadOnlyList<Widget> widgets = [];
        foreach (var item in items.Take(200))
        {
            if (!Enum.IsDefined(item.Type)) continue;
            var definition = WidgetCatalog.Get(item.Type);
            var ids = new List<int>();
            foreach (var reference in item.Variables ?? [])
            {
                var device = devices.FirstOrDefault(d => d.HardwareId is not null && d.HardwareId == reference.HardwareId) ?? devices.FirstOrDefault(d => d.Name == reference.Device);
                var variable = device?.Variables.FirstOrDefault(v => v.Channel == reference.Channel);
                if (variable is not null && definition.IsCompatible(variable)) ids.Add(variable.Id);
                else missing++;
            }
            var options = (item.Options ?? new WidgetOptions()) with { VariableIds = [.. ids.Take(definition.MaxVariables)] };
            widgets = GridLayout.Place(widgets, new Widget(Guid.CreateVersion7(), item.Type, item.X, item.Y, item.Width, item.Height, options));
        }
        return (document.Name is { Length: > 0 and <= 80 } name ? name : "Dashboard importado", widgets, missing);
    }
}
