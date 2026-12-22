using CodeControl.Insight.Application.Settings;

namespace CodeControl.Insight.Application.Abstractions;

public enum LinkState
{
    Disabled,
    Connecting,
    Connected,
    Failed
}

/// <summary>Situação de um broker, escrita para o usuário. <c>Id</c> vazio identifica o broker interno.</summary>
public sealed record LinkStatus(Guid Id, string Name, LinkState State, string Detail, int Clients = 0);

public sealed record ConnectionTestResult(bool Success, string Message, string? Hint = null);

public interface ICommunicationService
{
    IReadOnlyList<LinkStatus> Links { get; }
    event Action? Changed;

    /// <summary>Tenta conectar sem afetar as conexões em uso e traduz a falha em uma mensagem compreensível.</summary>
    Task<ConnectionTestResult> TestAsync(ExternalConnection connection, string password, CancellationToken cancellationToken);

    /// <summary>Verifica se a porta escolhida pode ser usada pelo broker interno.</summary>
    Task<ConnectionTestResult> TestInternalAsync(InternalBrokerSettings settings, CancellationToken cancellationToken);
}

public sealed record NetworkAddress(string Address, string Adapter);

public interface INetworkInfo
{
    /// <summary>Endereços IPv4 deste computador, com o mais provável de estar na rede das placas primeiro.</summary>
    IReadOnlyList<NetworkAddress> LocalAddresses();
}

public sealed record SyncStatus(bool Enabled, long Pending, bool Connected, string? Error, DateTime? LastSyncUtc);

public interface IExternalDatabaseService
{
    SyncStatus Status { get; }
    Task<ConnectionTestResult> TestAsync(ExternalDatabaseSettings settings, string password, CancellationToken cancellationToken);

    /// <summary>Lista as tabelas do Insight ausentes no banco externo. Vazio significa estrutura pronta.</summary>
    Task<IReadOnlyList<string>> FindMissingTablesAsync(ExternalDatabaseSettings settings, string password, CancellationToken cancellationToken);
    Task CreateSchemaAsync(ExternalDatabaseSettings settings, string password, CancellationToken cancellationToken);
}

public sealed record BackupFile(string Path, DateTime CreatedUtc, long Bytes);

public interface IBackupService
{
    string DefaultFolder { get; }
    Task<BackupFile> CreateAsync(string folder, CancellationToken cancellationToken);
    IReadOnlyList<BackupFile> List(string folder);

    /// <summary>Confere o arquivo e agenda a troca para a próxima abertura do aplicativo.</summary>
    Task ScheduleRestoreAsync(string path, CancellationToken cancellationToken);
}

public sealed record DatabaseInfo(string Path, long Bytes, long Records);

public interface IDatabaseMaintenance
{
    Task<DatabaseInfo> GetInfoAsync(CancellationToken cancellationToken);
    Task<long> CleanupAsync(CancellationToken cancellationToken);
}
