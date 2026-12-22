using System.Text.Json.Serialization;
using CodeControl.Insight.Domain.Acquisition;

namespace CodeControl.Insight.Application.Settings;

/// <summary>Identidade desta instalação. Aparece na placa pareada e no banco externo.</summary>
public sealed record InstallationSettings
{
    public string InstallationId { get; init; } = "";
}

public enum BrokerListenMode
{
    LocalNetwork,
    ThisComputer
}

public sealed record InternalBrokerSettings
{
    public bool Enabled { get; init; } = true;
    public int Port { get; init; } = 1883;
    public BrokerListenMode ListenMode { get; init; } = BrokerListenMode.LocalNetwork;

    /// <summary>Endereço específico de uma placa de rede. Vazio usa todas, restritas a clientes de rede privada.</summary>
    public string ListenAddress { get; init; } = "";
    public string UserName { get; init; } = "insight";
    public string PasswordProtected { get; init; } = "";
    public bool UseTls { get; init; }
    public string CertificatePath { get; init; } = "";
    public string CertificatePasswordProtected { get; init; } = "";
}

public sealed record ExternalConnection
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public bool Enabled { get; init; } = true;
    public string Name { get; init; } = "";
    public string Host { get; init; } = "";
    public int Port { get; init; } = 8883;
    public string UserName { get; init; } = "";
    public string PasswordProtected { get; init; } = "";
    public string ClientId { get; init; } = "";
    public bool UseTls { get; init; } = true;
    public int KeepAliveSeconds { get; init; } = 30;
    public int Qos { get; init; } = 1;
    public string BaseTopic { get; init; } = "codecontrol";
}

public sealed record ExternalConnectionsSettings
{
    public IReadOnlyList<ExternalConnection> Connections { get; init; } = [];
}

public sealed record AcquisitionSettings
{
    /// <summary>Tempo sem telemetria até considerar a placa offline.</summary>
    public int OfflineTimeoutSeconds { get; init; } = 15;

    /// <summary>Atraso entre origem e recebimento a partir do qual a leitura é marcada como atrasada.</summary>
    public int LateThresholdSeconds { get; init; } = 60;
    public IReadOnlyList<Shift> Shifts { get; init; } = ShiftSchedule.Default.Shifts;

    [JsonIgnore]
    public ShiftSchedule Schedule => new(Shifts);
}

public enum HistoryDestination
{
    LocalOnly,
    ExternalOnly,
    LocalAndExternal
}

public enum ExternalDatabaseKind
{
    SqlServer,
    MySql,
    PostgreSql
}

public sealed record ExternalDatabaseSettings
{
    public HistoryDestination Destination { get; init; } = HistoryDestination.LocalOnly;
    public ExternalDatabaseKind Kind { get; init; } = ExternalDatabaseKind.SqlServer;
    public string Server { get; init; } = "";
    public int Port { get; init; } = 1433;
    public string Database { get; init; } = "";
    public string UserName { get; init; } = "";
    public string PasswordProtected { get; init; } = "";
    public bool Encrypt { get; init; } = true;
    public bool TrustServerCertificate { get; init; }
    public int TimeoutSeconds { get; init; } = 10;

    public static int DefaultPort(ExternalDatabaseKind kind) => kind switch
    {
        ExternalDatabaseKind.MySql => 3306,
        ExternalDatabaseKind.PostgreSql => 5432,
        _ => 1433
    };
}

public sealed record RetentionSettings
{
    public bool AutoCleanup { get; init; } = true;
    public int RetentionDays { get; init; } = 365;
    public long? MaxRecords { get; init; }
    public int? MaxDatabaseMegabytes { get; init; } = 4096;
}

public sealed record BackupSettings
{
    public bool Automatic { get; init; } = true;
    public string Folder { get; init; } = "";
    public int KeepCopies { get; init; } = 7;
    public DateTime? LastBackupUtc { get; init; }
}

public enum AppTheme
{
    Light,
    Dark
}

public sealed record AppearanceSettings
{
    public AppTheme Theme { get; init; } = AppTheme.Light;
    public bool MenuCollapsed { get; init; }
}
