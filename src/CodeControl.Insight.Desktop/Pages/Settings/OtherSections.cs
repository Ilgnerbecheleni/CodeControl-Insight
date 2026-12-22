using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Desktop.Pages.Panels;
using CodeControl.Insight.Desktop.Shell;
using CodeControl.Insight.Desktop.Theme;
using CodeControl.Insight.Domain.Security;
using CodeControl.Insight.Infrastructure.Hosting;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages;

public sealed record UserLine(User User)
{
    public string Name => User.DisplayName;
    public string UserName => User.UserName;
    public string Role => ShellViewModel.RoleName(User.Role);
    public string LastLogin => User.LastLoginUtc is null ? "Nunca" : Present.DateTimeText(User.LastLoginUtc);
    public string Status => User.IsActive ? "Ativo" : "Inativo";
    public Controls.StatusKind Kind => User.IsActive ? Controls.StatusKind.Good : Controls.StatusKind.Neutral;
}

public sealed record AuditLine(string Time, string User, string Action, string Detail);

public sealed partial class UsersSection(IShell shell, UserService users, IAuditLog audit, PanelFactory panels) : SettingsSection(shell)
{
    [ObservableProperty] public partial IReadOnlyList<UserLine> Users { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<AuditLine> Audit { get; private set; } = [];

    public override async Task LoadAsync()
    {
        var (list, entries) = await Task.Run(async () => (await users.ListAsync(), await audit.ListAsync(200)));
        Users = [.. list.OrderBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase).Select(u => new UserLine(u))];
        Audit = [.. entries.Select(e => new AuditLine(Present.DateTimeText(e.AtUtc), e.UserName, e.Action, e.Detail))];
    }

    [RelayCommand] private void Add() => Shell.OpenPanel(panels.EditUser(null, () => _ = LoadAsync()));
    [RelayCommand] private void Edit(UserLine line) => Shell.OpenPanel(panels.EditUser(line.User, () => _ = LoadAsync()));
}

public sealed partial class AppearanceSection(IShell shell, ConfigurationService configuration, ThemeManager themes) : SettingsSection(shell)
{
    [ObservableProperty] public partial AppTheme Theme { get; set; } = configuration.Get<AppearanceSettings>().Theme;

    public override Task LoadAsync() => Task.CompletedTask;

    partial void OnThemeChanged(AppTheme value) => _ = ApplyAsync(value);

    private async Task ApplyAsync(AppTheme value)
    {
        if (configuration.Get<AppearanceSettings>() is var current && current.Theme == value) return;
        if (await RunAsync(() => configuration.SaveAppearanceAsync(current with { Theme = value }))) themes.Apply();
    }
}

public sealed record BackupLine(BackupFile File)
{
    public string Name => System.IO.Path.GetFileName(File.Path);
    public string Created => Present.DateTimeText(File.CreatedUtc);
    public string Size => $"{File.Bytes / 1048576.0:N1} MB";
}

public sealed partial class BackupSection(IShell shell, ConfigurationService configuration, IBackupService backups, IDesktop desktop, RuntimeMode mode) : SettingsSection(shell)
{
    [ObservableProperty] public partial bool Automatic { get; set; }
    [ObservableProperty] public partial string Folder { get; set; } = "";
    [ObservableProperty] public partial string KeepCopies { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<BackupLine> Files { get; private set; } = [];

    public override async Task LoadAsync()
    {
        var value = configuration.Get<BackupSettings>();
        (Automatic, Folder, KeepCopies) = (value.Automatic, value.Folder.Length > 0 ? value.Folder : backups.DefaultFolder, value.KeepCopies.ToString());
        await ListAsync();
    }

    private async Task ListAsync()
    {
        var folder = Folder;
        Files = [.. (await Task.Run(() => backups.List(folder))).Select(f => new BackupLine(f))];
    }

    [RelayCommand] private void PickFolder() => Folder = desktop.AskFolder("Pasta dos backups") ?? Folder;
    [RelayCommand] private void OpenFolder() => desktop.OpenFolder(Folder);

    [RelayCommand]
    private async Task SaveAsync()
    {
        var ok = await RunAsync(() =>
        {
            var reader = new FormReader();
            var keep = reader.Integer("KeepCopies", KeepCopies);
            reader.ThrowIfInvalid();
            var folder = Folder.Trim();
            return configuration.SaveBackupAsync(configuration.Get<BackupSettings>() with { Automatic = Automatic, KeepCopies = keep, Folder = folder == backups.DefaultFolder ? "" : folder });
        }, "Backup atualizado.");
        if (ok) await ListAsync();
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (await RunAsync(() => backups.CreateAsync(Folder, CancellationToken.None), "Backup criado.")) await ListAsync();
    }

    [RelayCommand]
    private Task RestoreFileAsync() => desktop.AskOpen("Escolher backup", "Backup do Insight (*.db)|*.db") is { } path ? RestoreAsync(path) : Task.CompletedTask;

    [RelayCommand]
    private async Task RestoreAsync(string path)
    {
        if (!await Shell.ConfirmAsync(new("Restaurar este backup?",
                "O aplicativo será reiniciado com os cadastros e o histórico do backup. O banco atual é guardado em uma cópia antes da troca.", "Restaurar e reiniciar", true))) return;
        if (await RunAsync(() => backups.ScheduleRestoreAsync(path, CancellationToken.None))) desktop.Restart(mode.IsDemo ? "--demo" : "");
    }
}

public sealed class LicenseSection(IShell shell, ILicenseService license) : SettingsSection(shell)
{
    public string Edition => license.Edition switch { LicenseEdition.Starter => "Starter", LicenseEdition.Professional => "Professional", _ => "Business" };
    public string Devices => license.Limits.MaxDevices?.ToString("N0") ?? "Sem limite";
    public string Dashboards => license.Limits.MaxDashboards?.ToString("N0") ?? "Sem limite";
    public string Retention => license.Limits.MaxRetentionDays is { } days ? $"{days:N0} dias" : "Sem limite";
    public string ExternalDatabase => license.Limits.ExternalDatabase ? "Incluído" : "Não incluído";
    public override Task LoadAsync() => Task.CompletedTask;
}

public sealed partial class DiagnosticsSection(IShell shell, ILiveData live, ICommunicationService communication, IExternalDatabaseService external, InsightHostOptions options, IDesktop desktop) : SettingsSection(shell)
{
    private static readonly DateTime StartedUtc = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();

    [ObservableProperty] public partial IReadOnlyList<Fact> Facts { get; private set; } = [];
    public string DataFolder => options.DataFolder;

    public override Task LoadAsync()
    {
        Tick(DateTime.UtcNow);
        return Task.CompletedTask;
    }

    public override void Tick(DateTime nowUtc)
    {
        var d = live.Diagnostics;
        Facts =
        [
            new("Versão", ShellViewModel.Version.Replace("Versão ", "")),
            new("Aberto há", Present.Duration(nowUtc - StartedUtc)),
            new("Memória em uso", $"{Environment.WorkingSet / 1048576.0:N0} MB"),
            new("Mensagens recebidas", d.Received.ToString("N0")),
            new("Mensagens ignoradas", d.Discarded.ToString("N0")),
            new("Fila de processamento", d.InboundQueue.ToString("N0")),
            new("Registros gravados", d.HistoryWritten.ToString("N0")),
            new("Fila de gravação", d.HistoryQueue.ToString("N0")),
            new("Registros não gravados", d.HistoryLost.ToString("N0")),
            new("Conexões ativas", communication.Links.Count(l => l.State == LinkState.Connected).ToString()),
            new("Pendentes no banco externo", external.Status.Pending.ToString("N0")),
            new("Banco local", d.DatabaseError ?? "Sem erros")
        ];
    }

    [RelayCommand] private void OpenLogs() => desktop.OpenFolder(options.LogFolder);

    [RelayCommand]
    private void CopyReport()
    {
        var text = string.Join(Environment.NewLine, Facts.Select(f => $"{f.Label}: {f.Value}").Prepend($"CodeControl Insight, {DateTime.Now:dd/MM/yyyy HH:mm}").Append($"Windows: {Environment.OSVersion.Version}"));
        Shell.Toast(desktop.Copy(text) ? "Diagnóstico copiado." : "Não foi possível copiar agora. Tente novamente.", ToastKind.Info);
    }
}

public sealed partial class SimulatedInput(ISimulator simulator, string board, string channel, bool isAnalog) : ObservableObject
{
    private bool _loading;
    public string Channel => channel;
    public bool IsAnalog => isAnalog;

    [ObservableProperty] public partial SimulatedSignal Signal { get; set; }
    [ObservableProperty] public partial double Milliamps { get; set; } = 12;
    [ObservableProperty] public partial bool State { get; set; }
    [ObservableProperty] public partial double PulsesPerMinute { get; set; }
    [ObservableProperty] public partial string Detail { get; private set; } = "";

    public void Read(SimulatedAnalog value)
    {
        _loading = true;
        (Signal, Milliamps) = (value.Signal, value.ManualMilliamps);
        Detail = $"{value.CurrentMilliamps:0.00} mA";
        _loading = false;
    }

    public void Read(SimulatedDigital value)
    {
        _loading = true;
        (State, PulsesPerMinute) = (value.State, value.PulsesPerMinute);
        Detail = $"{value.Counter:N0} pulsos";
        _loading = false;
    }

    partial void OnSignalChanged(SimulatedSignal value) => SendAnalog();
    partial void OnMilliampsChanged(double value) => SendAnalog();

    private void SendAnalog()
    {
        if (!_loading) simulator.SetAnalog(board, channel, Signal, Milliamps);
    }

    partial void OnStateChanged(bool value)
    {
        if (!_loading) simulator.SetDigital(board, channel, value);
    }

    partial void OnPulsesPerMinuteChanged(double value)
    {
        if (!_loading) simulator.SetPulseRate(board, channel, Math.Round(value));
    }

    [RelayCommand] private void Pulse() => simulator.Pulse(board, channel);
}

public sealed partial class SimulatedBoardItem : ObservableObject
{
    private readonly ISimulator _simulator;
    private bool _loading;

    public SimulatedBoardItem(ISimulator simulator, SimulatedBoardState state)
    {
        _simulator = simulator;
        HardwareId = state.HardwareId;
        Analog = [.. state.Analog.Select(a => new SimulatedInput(simulator, HardwareId, a.Channel, true))];
        Digital = [.. state.Digital.Select(d => new SimulatedInput(simulator, HardwareId, d.Channel, false))];
        Read(state);
    }

    public string HardwareId { get; }
    public IReadOnlyList<SimulatedInput> Analog { get; }
    public IReadOnlyList<SimulatedInput> Digital { get; }
    [ObservableProperty] public partial bool IsOnline { get; set; }

    public void Read(SimulatedBoardState state)
    {
        _loading = true;
        IsOnline = state.Online;
        _loading = false;
        foreach (var (item, value) in Analog.Zip(state.Analog)) item.Read(value);
        foreach (var (item, value) in Digital.Zip(state.Digital)) item.Read(value);
    }

    partial void OnIsOnlineChanged(bool value)
    {
        if (!_loading) _simulator.SetOnline(HardwareId, value);
    }

    [RelayCommand] private void Restart() => _simulator.Restart(HardwareId);
}

/// <summary>Controle manual das placas virtuais. Existe somente no modo demonstração.</summary>
public sealed partial class SimulatorSection(IShell shell, ISimulator simulator) : SettingsSection(shell)
{
    [ObservableProperty] public partial IReadOnlyList<SimulatedBoardItem> Boards { get; private set; } = [];
    [ObservableProperty] public partial SimulatedBoardItem? Selected { get; set; }

    public IReadOnlyList<Option<SimulatedSignal>> Signals { get; } =
        [new(SimulatedSignal.Wave, "Variação automática"), new(SimulatedSignal.Manual, "Valor manual"), new(SimulatedSignal.BrokenWire, "Fio rompido (0 mA)")];

    public override Task LoadAsync()
    {
        Boards = [.. simulator.Boards.Select(b => new SimulatedBoardItem(simulator, b))];
        Selected = Boards.FirstOrDefault();
        return Task.CompletedTask;
    }

    public override void Tick(DateTime nowUtc)
    {
        foreach (var (item, state) in Boards.Zip(simulator.Boards)) item.Read(state);
    }
}
