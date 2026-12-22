using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Security;

namespace CodeControl.Insight.Dashboards;

public sealed class DashboardService(IDashboardRepository dashboards, IDeviceRepository devices, ILicenseService license, ISession session, IAuditLog audit, TimeProvider clock)
{
    public Task<IReadOnlyList<Dashboard>> ListAsync(CancellationToken ct = default) => dashboards.ListAsync(ct);

    public async Task<Dashboard> CreateAsync(string name, IReadOnlyList<Widget> widgets, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        name = Dashboard.ValidateName(name);
        var existing = await dashboards.ListAsync(ct);
        if (license.Limits.MaxDashboards is { } max && existing.Count >= max) throw new DomainException($"Sua licença permite até {max} dashboards.");
        var dashboard = new Dashboard { Name = name, Widgets = widgets, CreatedAtUtc = clock.GetUtcNow().UtcDateTime, IsHome = existing.Count == 0 };
        await dashboards.SaveAsync(dashboard, ct);
        await audit.WriteAsync("Dashboard criado", name, ct);
        return dashboard;
    }

    public async Task SaveWidgetsAsync(Dashboard dashboard, IReadOnlyList<Widget> widgets, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        dashboard.Widgets = widgets;
        await dashboards.SaveAsync(dashboard, ct);
    }

    public async Task RenameAsync(Dashboard dashboard, string name, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        dashboard.Name = Dashboard.ValidateName(name);
        await dashboards.SaveAsync(dashboard, ct);
        await audit.WriteAsync("Dashboard renomeado", dashboard.Name, ct);
    }

    public Task<Dashboard> DuplicateAsync(Dashboard source, CancellationToken ct = default)
    {
        var name = $"{source.Name} (cópia)";
        return CreateAsync(name.Length > 80 ? name[^80..] : name, [.. source.Widgets.Select(w => w with { Id = Guid.CreateVersion7() })], ct);
    }

    public async Task SetHomeAsync(Dashboard dashboard, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        foreach (var other in (await dashboards.ListAsync(ct)).Where(d => d.IsHome && d.Id != dashboard.Id))
        {
            other.IsHome = false;
            await dashboards.SaveAsync(other, ct);
        }
        dashboard.IsHome = true;
        await dashboards.SaveAsync(dashboard, ct);
    }

    public async Task DeleteAsync(Dashboard dashboard, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        await dashboards.DeleteAsync(dashboard.Id, ct);
        await audit.WriteAsync("Dashboard excluído", dashboard.Name, ct);
    }

    public async Task<string> ExportAsync(Dashboard dashboard, CancellationToken ct = default) =>
        DashboardFile.Export(dashboard, await devices.ListAsync(ct));

    public async Task<(Dashboard Dashboard, int Missing)> ImportAsync(string text, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        var (name, widgets, missing) = DashboardFile.Import(text, await devices.ListAsync(ct));
        return (await CreateAsync(name, widgets, ct), missing);
    }
}
