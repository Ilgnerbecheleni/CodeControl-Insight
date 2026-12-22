using System.Collections.ObjectModel;
using System.Reflection;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Desktop.Controls;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Desktop.Pages;
using CodeControl.Insight.Domain.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodeControl.Insight.Desktop.Shell;

public sealed partial class MenuEntry(string key, string title, string icon) : ObservableObject
{
    public string Key { get; } = key;
    public string Title { get; } = title;
    public string Icon { get; } = icon;
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial int Badge { get; set; }
}

public sealed record ToastItem(string Message, ToastKind Kind);

public sealed class ConfirmViewModel(ConfirmRequest request, Action<bool> answer)
{
    public ConfirmRequest Request { get; } = request;
    public IRelayCommand AcceptCommand { get; } = new RelayCommand(() => answer(true));
    public IRelayCommand CancelCommand { get; } = new RelayCommand(() => answer(false));
}

/// <summary>Janela principal: menu, página atual, painel lateral, confirmações e avisos.</summary>
public sealed partial class ShellViewModel(
    IServiceProvider services, SessionService session, ILiveData live, ICommunicationService communication, IExternalDatabaseService external,
    ConfigurationService configuration, DeviceCatalog catalog, RuntimeMode mode, ILogger<ShellViewModel> logger) : ObservableObject, IShell
{
    private readonly SynchronizationContext _ui = SynchronizationContext.Current!;
    private readonly Dictionary<string, PageViewModel> _pages = [];

    public ObservableCollection<MenuEntry> Menu { get; } =
    [
        new("overview", "Visão geral", "Home"),
        new("devices", "Dispositivos", "Devices"),
        new("monitoring", "Monitoramento", "Pulse"),
        new("dashboards", "Dashboards", "Board"),
        new("history", "Histórico", "History"),
        new("alarms", "Alarmes", "Alert"),
        new("settings", "Configurações", "Settings")
    ];

    public ObservableCollection<ToastItem> Toasts { get; } = [];
    public bool IsDemo => mode.IsDemo;
    public static string Version { get; } = "Versão " + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "");

    [ObservableProperty] public partial PageViewModel? Page { get; private set; }
    [ObservableProperty] public partial PanelViewModel? Panel { get; private set; }
    [ObservableProperty] public partial ConfirmViewModel? Confirm { get; private set; }
    [ObservableProperty] public partial LoginViewModel? Login { get; private set; }
    [ObservableProperty] public partial bool IsMenuCollapsed { get; set; }
    [ObservableProperty] public partial bool IsFullScreen { get; set; }
    [ObservableProperty] public partial string UserName { get; private set; } = "";
    [ObservableProperty] public partial string UserRole { get; private set; } = "";
    [ObservableProperty] public partial string LinkText { get; private set; } = "";
    [ObservableProperty] public partial string LinkDetail { get; private set; } = "";
    [ObservableProperty] public partial StatusKind LinkKind { get; private set; }
    [ObservableProperty] public partial string DatabaseText { get; private set; } = "";
    [ObservableProperty] public partial string DatabaseDetail { get; private set; } = "";
    [ObservableProperty] public partial StatusKind DatabaseKind { get; private set; }

    public async Task StartAsync()
    {
        IsMenuCollapsed = configuration.Get<AppearanceSettings>().MenuCollapsed;
        await catalog.ReloadAsync();
        session.Changed += () => _ui.Post(_ => _ = RefreshSessionAsync(), null);
        await OnSessionChangedAsync();
    }

    private async Task RefreshSessionAsync()
    {
        try
        {
            await OnSessionChangedAsync();
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    private async Task OnSessionChangedAsync()
    {
        ClosePanel();
        Page?.Leave();
        Page = null;
        IsFullScreen = false;
        _pages.Clear();
        if (session.Current is not { } user)
        {
            var login = services.GetRequiredService<LoginViewModel>();
            await login.PrepareAsync();
            Login = login;
            return;
        }
        Login = null;
        UserName = user.DisplayName;
        UserRole = RoleName(user.Role);
        Navigate("overview");
    }

    public static string RoleName(UserRole role) => role switch
    {
        Domain.Security.UserRole.Administrator => "Administrador",
        Domain.Security.UserRole.Operator => "Operador",
        _ => "Visualizador"
    };

    [RelayCommand]
    private void GoTo(string page) => Navigate(page);

    public void Navigate(string page, object? argument = null)
    {
        ClosePanel();
        if (!_pages.TryGetValue(page, out var target))
        {
            target = page switch
            {
                "devices" => services.GetRequiredService<DevicesViewModel>(),
                "monitoring" => services.GetRequiredService<MonitoringViewModel>(),
                "dashboards" => services.GetRequiredService<DashboardsViewModel>(),
                "history" => services.GetRequiredService<HistoryViewModel>(),
                "alarms" => services.GetRequiredService<AlarmsViewModel>(),
                "settings" => services.GetRequiredService<SettingsViewModel>(),
                _ => services.GetRequiredService<OverviewViewModel>()
            };
            _pages[page] = target;
        }
        if (!ReferenceEquals(Page, target)) Page?.Leave();
        foreach (var entry in Menu) entry.IsSelected = entry.Key == page;
        Page = target;
        _ = EnterAsync(target, argument);
    }

    private async Task EnterAsync(PageViewModel page, object? argument)
    {
        try
        {
            await page.EnterAsync(argument);
            page.Tick(DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    [RelayCommand]
    private async Task ToggleMenuAsync()
    {
        IsMenuCollapsed = !IsMenuCollapsed;
        var appearance = configuration.Get<AppearanceSettings>() with { MenuCollapsed = IsMenuCollapsed };
        await Task.Run(() => configuration.SaveAppearanceAsync(appearance));
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        if (await ConfirmAsync(new("Sair da conta", "A aquisição de dados continua enquanto o aplicativo estiver aberto.", "Sair"))) session.Logout();
    }

    /// <summary>Atualização visual periódica, independente da frequência com que as placas publicam.</summary>
    public void Tick()
    {
        var now = DateTime.UtcNow;
        UpdateStatus();
        Page?.Tick(now);
        Panel?.Tick(now);
    }

    private void UpdateStatus()
    {
        var links = communication.Links.Where(l => l.State != LinkState.Disabled).ToList();
        var failed = links.Count(l => l.State == LinkState.Failed);
        (LinkText, LinkKind) = links.Count == 0 ? ("Comunicação desativada", StatusKind.Neutral)
            : failed == links.Count ? ("Sem comunicação", StatusKind.Danger)
            : failed > 0 ? ("Comunicação parcial", StatusKind.Warning)
            : links.Any(l => l.State == LinkState.Connecting) ? ("Conectando…", StatusKind.Warning)
            : ("Comunicação ativa", StatusKind.Good);
        LinkDetail = links.Count == 0 ? "Ative um broker em Configurações > Comunicação." : string.Join(Environment.NewLine, links.Select(l => $"{l.Name}: {l.Detail}"));

        var diagnostics = live.Diagnostics;
        var sync = external.Status;
        (DatabaseText, DatabaseKind) = diagnostics.DatabaseError is not null ? ("Falha no banco local", StatusKind.Danger)
            : sync is { Enabled: true, Connected: false } ? ("Banco externo pendente", StatusKind.Warning)
            : ("Banco de dados ativo", StatusKind.Good);
        DatabaseDetail = diagnostics.DatabaseError ?? (sync.Enabled
            ? $"Pendentes de sincronização: {sync.Pending:N0}{(sync.Error is null ? "" : Environment.NewLine + sync.Error)}"
            : $"Registros gravados nesta sessão: {diagnostics.HistoryWritten:N0}");
        Menu.First(m => m.Key == "alarms").Badge = live.PendingAlarms.Count(a => a.IsPending);
    }

    public void Toast(string message, ToastKind kind = ToastKind.Success)
    {
        var item = new ToastItem(message, kind);
        Toasts.Add(item);
        if (Toasts.Count > 4) Toasts.RemoveAt(0);
        _ = RemoveLater(item);

        async Task RemoveLater(ToastItem toast)
        {
            await Task.Delay(kind == ToastKind.Error ? 8000 : 4000);
            Toasts.Remove(toast);
        }
    }

    [RelayCommand]
    private void DismissToast(ToastItem item) => Toasts.Remove(item);

    public Task<bool> ConfirmAsync(ConfirmRequest request)
    {
        Confirm?.CancelCommand.Execute(null);
        var source = new TaskCompletionSource<bool>();
        Confirm = new ConfirmViewModel(request, answer =>
        {
            Confirm = null;
            source.TrySetResult(answer);
        });
        return source.Task;
    }

    public void OpenPanel(PanelViewModel panel)
    {
        Panel?.Closed();
        Panel = panel;
        panel.Tick(DateTime.UtcNow);
    }

    [RelayCommand]
    public void ClosePanel()
    {
        var closing = Panel;
        Panel = null;
        closing?.Closed();
    }

    public void Report(Exception exception)
    {
        logger.LogError(exception, "Falha inesperada na interface");
        Toast("Algo não saiu como esperado. O detalhe foi registrado no log de diagnóstico.", ToastKind.Error);
    }

    /// <summary>Esc fecha, nesta ordem: confirmação, painel lateral e tela cheia.</summary>
    [RelayCommand]
    private void Escape()
    {
        if (Confirm is { } confirm) confirm.CancelCommand.Execute(null);
        else if (Panel is not null) ClosePanel();
        else IsFullScreen = false;
    }
}
