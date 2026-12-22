using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Desktop.Pages;
using CodeControl.Insight.Desktop.Shell;
using CodeControl.Insight.Desktop.Theme;
using CodeControl.Insight.Infrastructure.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeControl.Insight.Desktop;

public partial class App
{
    private IHost? _host;
    private Mutex? _instance;
    private string? _restartArguments;

    public IServiceProvider Services => _host!.Services;

    /// <summary>Usado pelos testes de interface para trocar a pasta de dados e os diálogos do Windows.</summary>
    public InsightHostOptions? Options { get; init; }
    public Action<IServiceCollection>? ConfigureServices { get; init; }

    public App()
    {
        // Precisa ser no construtor: dentro de um método assíncrono a cultura valeria só até o fim dele.
        var culture = CultureInfo.GetCultureInfo("pt-BR");
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = culture;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(culture.IetfLanguageTag)));
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            await StartAsync(e.Args);
        }
        catch (Exception ex)
        {
            WriteStartupError(ex);
            MessageBox.Show($"Não foi possível iniciar o CodeControl Insight.\n\n{ex.Message}\n\nOs detalhes estão em %LOCALAPPDATA%\\CodeControl\\Insight\\Logs.", "CodeControl Insight", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>O log normal pode ainda não existir quando a abertura falha.</summary>
    private void WriteStartupError(Exception error)
    {
        try
        {
            var folder = (Options ?? InsightHostOptions.Default(false)).LogFolder;
            System.IO.Directory.CreateDirectory(folder);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "falha-na-abertura.log"), $"{DateTime.Now:s} {error}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // Sem acesso à pasta, resta a mensagem na tela.
        }
    }

    private async Task StartAsync(string[] args)
    {
        var options = Options ?? InsightHostOptions.Default(args.Contains("--demo"));
        // Duas cópias abertas disputariam o mesmo banco e a mesma porta. A demonstração pode conviver com o uso real.
        _instance = new Mutex(true, $"CodeControl.Insight.{(options.IsDemo ? "Demo" : "Main")}", out var first);
        if (!first && !await WaitPreviousInstanceAsync())
        {
            MessageBox.Show("O CodeControl Insight já está aberto.", "CodeControl Insight", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        ChartTheme.Configure();
        _host = InsightHost.Build(options, services =>
        {
            AddDesktop(services);
            ConfigureServices?.Invoke(services);
        });
        var logger = Services.GetRequiredService<ILogger<App>>();
        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            Services.GetRequiredService<IShell>().Report(x.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, x) => logger.LogCritical(x.ExceptionObject as Exception, "Falha não tratada");
        TaskScheduler.UnobservedTaskException += (_, x) =>
        {
            logger.LogError(x.Exception, "Falha em tarefa de segundo plano");
            x.SetObserved();
        };

        await Task.Run(() => _host.InitializeAndStartAsync());
        Services.GetRequiredService<ThemeManager>().Apply();
        var shell = Services.GetRequiredService<ShellViewModel>();
        MainWindow = new MainWindow(shell);
        MainWindow.Closed += async (_, _) => await StopAsync();
        MainWindow.Show();
        await shell.StartAsync();
    }

    private async Task<bool> WaitPreviousInstanceAsync()
    {
        // Ao reiniciar pelo próprio aplicativo, a cópia anterior ainda pode estar gravando os últimos dados.
        for (var i = 0; i < 40 && Environment.GetCommandLineArgs().Contains("--restart"); i++)
        {
            await Task.Delay(500);
            _instance!.Dispose();
            _instance = new Mutex(true, _instanceName(), out var first);
            if (first) return true;
        }
        return false;

        static string _instanceName() => $"CodeControl.Insight.{(Environment.GetCommandLineArgs().Contains("--demo") ? "Demo" : "Main")}";
    }

    private static void AddDesktop(IServiceCollection services)
    {
        services.AddSingleton<IDesktop, WindowsDesktop>();
        services.AddSingleton<ThemeManager>();
        services.AddSingleton<DeviceCatalog>();
        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<IShell>(p => p.GetRequiredService<ShellViewModel>());
        services.AddTransient<LoginViewModel>();
        services.AddTransient<OverviewViewModel>();
        services.AddTransient<DevicesViewModel>();
        services.AddTransient<MonitoringViewModel>();
        services.AddTransient<DashboardsViewModel>();
        services.AddTransient<HistoryViewModel>();
        services.AddTransient<AlarmsViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddSingleton<PanelFactory>();
    }

    public void Restart(string arguments)
    {
        _restartArguments = $"{arguments} --restart".Trim();
        MainWindow!.Close();
    }

    /// <summary>Encerra com segurança: para a comunicação, grava o que está na fila e só então fecha.</summary>
    private async Task StopAsync()
    {
        try
        {
            if (_host is { } host)
            {
                await Task.Run(() => host.StopAsync());
                host.Dispose();
            }
        }
        finally
        {
            _instance?.Dispose();
            if (_restartArguments is { } arguments) Process.Start(new ProcessStartInfo(Environment.ProcessPath!, arguments) { UseShellExecute = false });
            Shutdown();
        }
    }
}
