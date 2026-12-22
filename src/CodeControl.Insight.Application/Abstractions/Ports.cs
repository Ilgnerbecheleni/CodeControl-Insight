using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.History;
using CodeControl.Insight.Domain.Security;

namespace CodeControl.Insight.Application.Abstractions;

/// <summary>Entrada do núcleo de aquisição. A comunicação entrega aqui o que recebeu.</summary>
public interface IFrameSink
{
    ValueTask PostAsync(DeviceFrame frame, CancellationToken cancellationToken = default);
}

public enum DeviceCommandKind
{
    Pair,
    Release,
    Identify,
    Config
}

public sealed record DeviceCommand(DeviceCommandKind Kind, string RequestId)
{
    public string? InstallationId { get; init; }

    /// <summary>Prova de posse do código de autorização. O código em si nunca trafega.</summary>
    public string? Proof { get; init; }
    public int? PublishIntervalSeconds { get; init; }
    public IReadOnlyDictionary<string, CountEdge>? CounterEdges { get; init; }
}

public interface IDeviceCommandSender
{
    /// <summary>Envia o comando pela conexão em que a placa foi vista. Retorna falso se ela não estiver acessível.</summary>
    Task<bool> SendAsync(string hardwareId, DeviceCommand command, CancellationToken cancellationToken);
}

public interface IDeviceRepository
{
    Task<IReadOnlyList<Device>> ListAsync(CancellationToken cancellationToken = default);
    Task<Device?> FindAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Device?> FindByHardwareIdAsync(string hardwareId, CancellationToken cancellationToken = default);
    Task AddAsync(Device device, CancellationToken cancellationToken = default);
    Task UpdateAsync(Device device, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}

/// <summary>Tudo que precisa ser gravado de forma atômica em um ciclo de persistência.</summary>
public sealed record HistoryBatch
{
    public IReadOnlyList<AnalogSample> Analog { get; init; } = [];
    public IReadOnlyList<DigitalEvent> Digital { get; init; } = [];
    public IReadOnlyList<PeriodTotal> Periods { get; init; } = [];
    public IReadOnlyList<VariableState> States { get; init; } = [];
    public bool IsEmpty => Analog.Count + Digital.Count + Periods.Count + States.Count == 0;
}

public interface IHistoryStore
{
    Task WriteAsync(IReadOnlyList<HistoryBatch> batches, HistoryDestination destination, CancellationToken cancellationToken);
    Task<IReadOnlyList<VariableState>> LoadStatesAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<PeriodTotal>> LoadPeriodsAsync(DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<int>? variableIds, CancellationToken cancellationToken);
}

/// <summary>Consultas de histórico. As leituras longas são entregues em fluxo, sem carregar tudo na memória.</summary>
public interface IHistoryReader
{
    IAsyncEnumerable<AnalogSample> StreamAnalogAsync(int variableId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken);
    IAsyncEnumerable<DigitalEvent> StreamDigitalAsync(int variableId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken);
    Task<DigitalEvent?> FindDigitalBeforeAsync(int variableId, DateTime utc, CancellationToken cancellationToken);
    Task<IReadOnlyList<PeriodTotal>> ReadPeriodsAsync(IReadOnlyCollection<int> variableIds, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken);
    Task<IReadOnlyList<AnalogSample>> ReadAnalogPageAsync(int variableId, DateTime fromUtc, DateTime toUtc, QualityFilter filter, int skip, int take, CancellationToken cancellationToken);
    Task<IReadOnlyList<DigitalEvent>> ReadDigitalPageAsync(int variableId, DateTime fromUtc, DateTime toUtc, QualityFilter filter, int skip, int take, CancellationToken cancellationToken);
}

public enum QualityFilter
{
    All,
    GoodOnly,
    ProblemsOnly
}

public interface IAlarmRepository
{
    Task<IReadOnlyList<AlarmRule>> ListRulesAsync(CancellationToken cancellationToken = default);
    Task SaveRuleAsync(AlarmRule rule, CancellationToken cancellationToken = default);
    Task DeleteRuleAsync(int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AlarmEvent>> ListPendingEventsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AlarmEvent>> QueryEventsAsync(DateTime fromUtc, DateTime toUtc, int skip, int take, CancellationToken cancellationToken = default);
    Task SaveEventAsync(AlarmEvent alarmEvent, CancellationToken cancellationToken = default);
}

public interface IUserRepository
{
    Task<IReadOnlyList<User>> ListAsync(CancellationToken cancellationToken = default);
    Task<User?> FindByNameAsync(string userName, CancellationToken cancellationToken = default);
    Task SaveAsync(User user, CancellationToken cancellationToken = default);
}

public interface IAuditLog
{
    Task WriteAsync(string action, string detail, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AuditEntry>> ListAsync(int take, CancellationToken cancellationToken = default);
}

public interface ISettingsStore
{
    /// <summary>Lê a configuração do cache em memória; devolve o valor padrão quando ainda não foi salva.</summary>
    T Get<T>() where T : class, new();
    Task SaveAsync<T>(T value, CancellationToken cancellationToken = default) where T : class, new();

    /// <summary>Informa o tipo da configuração alterada.</summary>
    event Action<Type>? Changed;
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string hash);
}

/// <summary>Protege credenciais em repouso. No Windows usa DPAPI, atrelado à conta do usuário.</summary>
public interface ISecretProtector
{
    string Protect(string plainText);

    /// <summary>Devolve nulo quando o segredo foi protegido em outro computador ou conta.</summary>
    string? Unprotect(string? protectedText);
}

/// <summary>Ponto de extensão para e-mail, Telegram e webhook. A versão atual avisa somente dentro do aplicativo.</summary>
public interface IAlarmNotificationChannel
{
    Task NotifyAsync(AlarmEvent alarmEvent, CancellationToken cancellationToken);
}
