using System.Text.Json;
using System.Text.Json.Serialization;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CodeControl.Insight.Persistence.Local;

/// <summary>Linha de configuração. O valor é o objeto de configuração serializado em JSON.</summary>
public sealed class SettingRow
{
    public required string Key { get; init; }
    public required string Value { get; set; }
}

public sealed class DashboardRow
{
    public Guid Id { get; init; }
    public string Name { get; set; } = "";
    public bool IsHome { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public List<DashboardWidgetRow> Widgets { get; set; } = [];
}

public sealed class DashboardWidgetRow
{
    public Guid Id { get; init; }
    public Guid DashboardId { get; set; }
    public int Position { get; set; }
    public required string Type { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public required string Options { get; set; }
}

/// <summary>
/// Cadastros e configurações. As tabelas de histórico são criadas na migração e acessadas por SQL
/// direto em <see cref="HistoryStore"/>, porque o volume pede inserção em lote.
/// </summary>
public sealed class InsightDbContext(DbContextOptions<InsightDbContext> options) : DbContext(options)
{
    internal static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Variable> Variables => Set<Variable>();
    public DbSet<AlarmRule> AlarmRules => Set<AlarmRule>();
    public DbSet<AlarmEvent> AlarmEvents => Set<AlarmEvent>();
    public DbSet<User> Users => Set<User>();
    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();
    public DbSet<SettingRow> Settings => Set<SettingRow>();
    public DbSet<DashboardRow> Dashboards => Set<DashboardRow>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        configuration.Properties<DateTime>().HaveConversion<UtcConverter>();
        configuration.Properties<Enum>().HaveConversion<string>();
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Device>(e =>
        {
            e.ToTable("Devices");
            e.Property(d => d.Id).ValueGeneratedNever();
            e.HasIndex(d => d.HardwareId).IsUnique();
            e.HasMany(d => d.Variables).WithOne().HasForeignKey(v => v.DeviceId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(d => d.Variables).UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
        });
        model.Entity<Variable>(e =>
        {
            e.ToTable("Variables");
            e.HasIndex(v => new { v.DeviceId, v.Channel }).IsUnique();
            e.Ignore(v => v.Type);
            e.Ignore(v => v.Unit);
            e.Property(v => v.Analog).HasConversion(v => JsonSerializer.Serialize(v, Json), v => JsonSerializer.Deserialize<AnalogSettings>(v, Json));
            e.Property(v => v.Digital).HasConversion(v => JsonSerializer.Serialize(v, Json), v => JsonSerializer.Deserialize<DigitalSettings>(v, Json));
        });
        model.Entity<AlarmRule>(e =>
        {
            e.ToTable("AlarmRules");
            e.HasOne<Device>().WithMany().HasForeignKey(r => r.DeviceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Variable>().WithMany().HasForeignKey(r => r.VariableId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<AlarmEvent>(e =>
        {
            e.ToTable("AlarmEvents");
            e.HasIndex(a => a.ActivatedAtUtc);
        });
        model.Entity<User>(e =>
        {
            e.ToTable("Users");
            e.Property(u => u.UserName).UseCollation("NOCASE");
            e.HasIndex(u => u.UserName).IsUnique();
        });
        model.Entity<AuditEntry>(e =>
        {
            e.ToTable("AuditLog");
            e.HasIndex(a => a.AtUtc);
        });
        model.Entity<SettingRow>(e =>
        {
            e.ToTable("Settings");
            e.HasKey(s => s.Key);
        });
        model.Entity<DashboardRow>(e =>
        {
            e.ToTable("Dashboards");
            e.HasMany(d => d.Widgets).WithOne().HasForeignKey(w => w.DashboardId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<DashboardWidgetRow>().ToTable("DashboardWidgets");
    }

    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
}
