using CodeControl.Insight.Domain;

namespace CodeControl.Insight.Dashboards;

public sealed class Dashboard
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public string Name { get; set; } = "";
    public bool IsHome { get; set; }
    public DateTime CreatedAtUtc { get; init; }
    public IReadOnlyList<Widget> Widgets { get; set; } = [];

    public static string ValidateName(string? name)
    {
        name = (name ?? "").Trim();
        if (name.Length is 0 or > 80) throw new ValidationException([new(nameof(Name), "Informe um nome de até 80 caracteres.")]);
        return name;
    }
}

public interface IDashboardRepository
{
    Task<IReadOnlyList<Dashboard>> ListAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(Dashboard dashboard, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
