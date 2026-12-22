using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Desktop.Controls;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages;

public sealed partial class DatabaseSection(IShell shell, ConfigurationService configuration, IExternalDatabaseService external, IDatabaseMaintenance maintenance) : SettingsSection(shell)
{
    [ObservableProperty] public partial string LocalInfo { get; private set; } = "";
    [ObservableProperty] public partial string LocalPath { get; private set; } = "";
    [ObservableProperty] public partial bool AutoCleanup { get; set; }
    [ObservableProperty] public partial string RetentionDays { get; set; } = "";
    [ObservableProperty] public partial string MaxRecords { get; set; } = "";
    [ObservableProperty] public partial string MaxMegabytes { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesExternal))]
    public partial HistoryDestination Destination { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSqlServer))]
    public partial ExternalDatabaseKind Kind { get; set; }

    [ObservableProperty] public partial string Server { get; set; } = "";
    [ObservableProperty] public partial string Port { get; set; } = "";
    [ObservableProperty] public partial string Database { get; set; } = "";
    [ObservableProperty] public partial string UserName { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial bool Encrypt { get; set; }
    [ObservableProperty] public partial bool TrustServerCertificate { get; set; }
    [ObservableProperty] public partial string Timeout { get; set; } = "";
    [ObservableProperty] public partial ConnectionTestResult? TestResult { get; private set; }
    [ObservableProperty] public partial string SyncText { get; private set; } = "";
    [ObservableProperty] public partial StatusKind SyncKind { get; private set; }
    [ObservableProperty] public partial string SyncDetail { get; private set; } = "";

    public bool UsesExternal => Destination != HistoryDestination.LocalOnly;
    public bool IsSqlServer => Kind == ExternalDatabaseKind.SqlServer;

    partial void OnKindChanged(ExternalDatabaseKind oldValue, ExternalDatabaseKind newValue)
    {
        if (Port == ExternalDatabaseSettings.DefaultPort(oldValue).ToString()) Port = ExternalDatabaseSettings.DefaultPort(newValue).ToString();
    }

    public override async Task LoadAsync()
    {
        var retention = configuration.Get<RetentionSettings>();
        (AutoCleanup, RetentionDays, MaxRecords, MaxMegabytes) = (retention.AutoCleanup, retention.RetentionDays.ToString(), retention.MaxRecords?.ToString() ?? "", retention.MaxDatabaseMegabytes?.ToString() ?? "");
        var e = configuration.Get<ExternalDatabaseSettings>();
        (Destination, Kind, Server, Port, Database, UserName) = (e.Destination, e.Kind, e.Server, e.Port.ToString(), e.Database, e.UserName);
        (Encrypt, TrustServerCertificate, Timeout) = (e.Encrypt, e.TrustServerCertificate, e.TimeoutSeconds.ToString());
        Password = e.PasswordProtected.Length > 0 ? configuration.Reveal(e.PasswordProtected) : "";
        Tick(DateTime.UtcNow);
        await LoadInfoAsync();
    }

    private async Task LoadInfoAsync()
    {
        var info = await Task.Run(() => maintenance.GetInfoAsync(CancellationToken.None));
        LocalInfo = $"{info.Records:N0} registros · {info.Bytes / 1048576.0:N1} MB";
        LocalPath = info.Path;
    }

    public override void Tick(DateTime nowUtc)
    {
        var status = external.Status;
        (SyncText, SyncKind) = !status.Enabled ? ("Desativado", StatusKind.Neutral) : status.Connected ? ("Sincronizando", StatusKind.Good) : ("Aguardando conexão", StatusKind.Warning);
        SyncDetail = !status.Enabled ? "" : string.Join(" ", new[]
        {
            $"{status.Pending:N0} registros pendentes.",
            status.LastSyncUtc is { } last ? $"Último envio: {Present.Ago(last, nowUtc).ToLower()}." : null,
            status.Error
        }.OfType<string>());
    }

    [RelayCommand]
    private Task SaveRetentionAsync() => RunAsync(() =>
    {
        var reader = new FormReader();
        var value = new RetentionSettings
        {
            AutoCleanup = AutoCleanup,
            RetentionDays = reader.Integer("RetentionDays", RetentionDays),
            MaxRecords = string.IsNullOrWhiteSpace(MaxRecords) ? null : (long)reader.Number("MaxRecords", MaxRecords),
            MaxDatabaseMegabytes = string.IsNullOrWhiteSpace(MaxMegabytes) ? null : reader.Integer("MaxDatabaseMegabytes", MaxMegabytes)
        };
        reader.ThrowIfInvalid();
        return configuration.SaveRetentionAsync(value);
    }, "Retenção atualizada.");

    [RelayCommand]
    private async Task CleanupAsync()
    {
        if (!await Shell.ConfirmAsync(new("Limpar registros antigos?", "Os registros além da retenção salva serão apagados deste computador. Essa ação não pode ser desfeita.", "Limpar agora", true))) return;
        long removed = 0;
        if (!await RunAsync(async () => removed = await maintenance.CleanupAsync(CancellationToken.None))) return;
        Shell.Toast(removed == 0 ? "Nenhum registro ultrapassava a retenção." : $"{removed:N0} registros antigos removidos.");
        await LoadInfoAsync();
    }

    private ExternalDatabaseSettings Read()
    {
        var reader = new FormReader();
        var value = new ExternalDatabaseSettings
        {
            Destination = Destination, Kind = Kind, Server = Server.Trim(), Database = Database.Trim(), UserName = UserName.Trim(), Encrypt = Encrypt, TrustServerCertificate = TrustServerCertificate,
            Port = reader.Integer("Port", Port), TimeoutSeconds = reader.Integer("TimeoutSeconds", Timeout)
        };
        reader.ThrowIfInvalid();
        var errors = UsesExternal ? ConfigurationService.ValidateExternalDatabase(value).ToList() : [];
        return errors.Count > 0 ? throw new ValidationException(errors) : value;
    }

    [RelayCommand]
    private Task TestAsync() => RunAsync(async () =>
    {
        TestResult = null;
        TestResult = await external.TestAsync(Read(), Password, CancellationToken.None);
    });

    [RelayCommand]
    private Task VerifyAsync() => RunAsync(async () =>
    {
        TestResult = null;
        TestResult = await FindMissingAsync() is { Count: > 0 } missing
            ? new(false, "A estrutura ainda não está completa.", $"Faltam as tabelas: {string.Join(", ", missing)}. Use Criar estrutura.")
            : new(true, "A estrutura está pronta para uso.");
    });

    /// <summary>Verifica a conexão antes de listar as tabelas para que o erro mostrado seja o da conexão.</summary>
    private async Task<IReadOnlyList<string>> FindMissingAsync()
    {
        var settings = Read();
        var test = await external.TestAsync(settings, Password, CancellationToken.None);
        return test.Success ? await external.FindMissingTablesAsync(settings, Password, CancellationToken.None) : throw new DomainException($"{test.Message} {test.Hint}".Trim());
    }

    [RelayCommand]
    private async Task CreateSchemaAsync()
    {
        IReadOnlyList<string> missing = [];
        if (!await RunAsync(async () => missing = await FindMissingAsync())) return;
        if (missing.Count == 0)
        {
            Shell.Toast("A estrutura já existe. Nada foi alterado.", ToastKind.Info);
            return;
        }
        if (!await Shell.ConfirmAsync(new("Criar a estrutura no banco externo?",
                $"Serão criadas em \"{Database}\", no servidor {Server}, as tabelas: {string.Join(", ", missing)}. Nenhuma tabela existente é alterada ou apagada.", "Criar estrutura"))) return;
        await RunAsync(async () =>
        {
            await external.CreateSchemaAsync(Read(), Password, CancellationToken.None);
            TestResult = new(true, "Estrutura criada.", "Agora salve para começar a gravar no banco externo.");
        }, "Estrutura criada no banco externo.");
    }

    [RelayCommand]
    private async Task SaveExternalAsync()
    {
        if (UsesExternal)
        {
            // Salvar com banco inacessível acumularia pendências sem a pessoa saber por quê.
            IReadOnlyList<string> missing = [];
            if (!await RunAsync(async () => missing = await FindMissingAsync())) return;
            if (missing.Count > 0)
            {
                TestResult = new(false, "O banco está acessível, mas falta a estrutura.", "Use Criar estrutura antes de salvar.");
                return;
            }
        }
        await RunAsync(() => configuration.SaveExternalDatabaseAsync(Read(), Password), "Destino do histórico atualizado.");
    }
}
