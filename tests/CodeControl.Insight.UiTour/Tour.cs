using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.History;
using CodeControl.Insight.Dashboards;
using CodeControl.Insight.Desktop;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Desktop.Pages;
using CodeControl.Insight.Desktop.Pages.Panels;
using CodeControl.Insight.Desktop.Shell;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Application.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace CodeControl.Insight.UiTour;

/// <summary>Percorre o aplicativo pelos mesmos comandos que os botões acionam.</summary>
public sealed class Tour(App app, string output, BindingErrors bindings, string? only)
{
    private int _shot;

    public List<string> Failures { get; } = [];
    private ShellViewModel Shell => app.Services.GetRequiredService<ShellViewModel>();
    private DeviceCatalog Catalog => app.Services.GetRequiredService<DeviceCatalog>();

    public async Task RunAsync(bool isDemo)
    {
        try
        {
            await Until(() => app.MainWindow is { IsLoaded: true } && (Shell.Login is not null || Shell.Page is not null), 60, "abrir o aplicativo");
            if (isDemo) await DemoAsync();
            else await FirstRunAsync();
        }
        catch (Exception ex)
        {
            Fail($"Exceção: {ex}");
        }
        app.MainWindow?.Close();
    }

    // Primeiro uso ---------------------------------------------------------------------------------------

    private async Task FirstRunAsync()
    {
        var login = Shell.Login!;
        Check(login.IsFirstRun, "o primeiro acesso pede a criação do administrador");
        await login.EnterCommand.ExecuteAsync(null);
        Check(login.Errors["DisplayName"] is not null && login.Errors["Password"] is not null, "campos vazios mostram erro ao lado");
        await ShotAsync("primeiro-acesso");

        (login.DisplayName, login.UserName, login.Password, login.PasswordAgain) = ("Ana Souza", "ana", "senha-forte-1", "senha-forte-1");
        await login.EnterCommand.ExecuteAsync(null);
        await Until(() => Shell.Page is OverviewViewModel, 10, "entrar após criar o administrador");
        await ShotAsync("visao-geral-vazia");

        Shell.Navigate("devices");
        await ShotAsync("dispositivos-vazio");
        ((DevicesViewModel)Shell.Page!).AddCommand.Execute(null);
        var board = (BoardPanel)Shell.Panel!;
        await board.SaveCommand.ExecuteAsync(null);
        Check(board.Errors["Name"] is not null && board.Errors["Location"] is not null, "nome e local são obrigatórios");
        await ShotAsync("adicionar-dispositivo");
        (board.Name, board.Location) = ("Painel Principal", "Sala de Máquinas");
        await board.SaveCommand.ExecuteAsync(null);
        await Until(() => Catalog.Devices.Count == 1 && Shell.Page is DevicesViewModel { HasDevices: true }, 10, "cadastrar sem placa");
        Check(Catalog.Devices[0].Variables.Count == 8, "as oito entradas são criadas automaticamente");
        await ShotAsync("dispositivo-sem-placa");

        Shell.Navigate("dashboards");
        await ShotAsync("dashboards-vazio");
        Shell.Navigate("settings", "Comunicação MQTT");
        await ShotAsync("comunicacao");
        var communication = (CommunicationSection)((SettingsViewModel)Shell.Page!).Section!;
        await communication.TestCommand.ExecuteAsync(null);
        Check(communication.TestResult is not null, "o teste do broker interno responde");
        await ShotAsync("comunicacao-testada");
        communication.AddConnectionCommand.Execute(null);
        await ShotAsync("conexao-externa");
        Shell.ClosePanel();
        await SettingAsync("Banco de dados", async section =>
        {
            ((DatabaseSection)section).Destination = HistoryDestination.LocalAndExternal;
            await ((DatabaseSection)section).TestCommand.ExecuteAsync(null);
            Check(section.Errors["Server"] is not null, "o banco externo exige servidor");
        });
        Shell.LogoutCommand.Execute(null);
        await ShotAsync("confirmacao");
        Shell.Confirm!.AcceptCommand.Execute(null);
        await Until(() => Shell.Login is not null, 10, "sair");
        Shell.Login!.UserName = "ana";
        Shell.Login.Password = "errada";
        await Shell.Login.EnterCommand.ExecuteAsync(null);
        Check(Shell.Login.Message is not null, "senha incorreta é recusada");
        await ShotAsync("login");
    }

    // Demonstração ---------------------------------------------------------------------------------------

    private async Task DemoAsync()
    {
        await Until(() => Shell.Page is OverviewViewModel && Catalog.Devices.Count > 0, 30, "abrir a demonstração");
        await Task.Delay(TimeSpan.FromSeconds(4));
        if (Wanted("visao")) await ShotAsync("visao-geral");
        if (Wanted("dispositivos")) await DevicesAsync();
        if (Wanted("monitoramento")) await MonitoringAsync();
        if (Wanted("dashboards")) await DashboardsAsync();
        if (Wanted("historico")) await HistoryAsync();
        if (Wanted("alarmes")) await AlarmsAsync();
        if (Wanted("config")) await SettingsAsync();
        if (Wanted("escuro")) await DarkAsync();
    }

    private bool Wanted(string step) => only is null || only == step;

    private async Task DevicesAsync()
    {
        Shell.Navigate("devices");
        await ShotAsync("dispositivos");
        var page = (DevicesViewModel)Shell.Page!;
        var analog = page.Selected!.Channels.First(c => c.Channel == "AI1");
        page.ConfigureChannelCommand.Execute(analog);
        await ShotAsync("configurar-analogica");
        var panel = (AnalogPanel)Shell.Panel!;
        var scale = panel.ScaleMax;
        panel.ScaleMax = "abc";
        await panel.SaveCommand.ExecuteAsync(null);
        Check(panel.Errors["ScaleMax"] is not null, "escala inválida mostra erro no campo");
        panel.ScaleMax = scale;
        await panel.SaveCommand.ExecuteAsync(null);
        await Until(() => Shell.Panel is null, 5, "salvar a entrada analógica");
        page.ConfigureChannelCommand.Execute(page.Selected!.Channels.First(c => c.Channel == "DI1"));
        await ShotAsync("configurar-digital");
        ((DigitalPanel)Shell.Panel!).Mode = DigitalMode.Counter;
        await ShotAsync("configurar-contador");
        Shell.ClosePanel();
        page.AddCommand.Execute(null);
        await Until(() => ((BoardPanel)Shell.Panel!).Boards.Count > 0, 10, "encontrar a placa simulada livre");
        await ShotAsync("parear-placa");
        Shell.ClosePanel();
    }

    private async Task MonitoringAsync()
    {
        Shell.Navigate("monitoring");
        await ShotAsync("monitoramento-tabela");
        var page = (MonitoringViewModel)Shell.Page!;
        page.ShowCards = true;
        await ShotAsync("monitoramento-cartoes");
        page.ShowCards = false;
        page.Search = "zzz";
        await ShotAsync("monitoramento-sem-resultado");
        page.Search = "";
        foreach (var type in new[] { VariableType.Analog, VariableType.Counter })
        {
            var item = page.View.Cast<VariableItem>().First(i => i.Variable.Type == type);
            page.OpenCommand.Execute(item);
            await Task.Delay(1500);
            await ShotAsync("detalhes-" + type.ToString().ToLowerInvariant());
        }
        Shell.ClosePanel();
    }

    private async Task DashboardsAsync()
    {
        Shell.Navigate("dashboards");
        var page = (DashboardsViewModel)Shell.Page!;
        await Until(() => page.IsLoaded, 10, "carregar os dashboards");
        await Task.Delay(1500);
        await ShotAsync("dashboard");

        page.CreateCommand.Execute(null);
        var create = (NewDashboardPanel)Shell.Panel!;
        create.Selected = create.Templates.First(t => t.Template?.Key == "tanks");
        await ShotAsync("novo-dashboard");
        create.Selected = create.Templates[0];
        create.Name = "Todos os componentes";
        await create.SaveCommand.ExecuteAsync(null);
        await Until(() => page.IsEditing && page.Current?.Name == "Todos os componentes", 10, "criar um dashboard em branco");
        foreach (var definition in WidgetCatalog.Items) page.AddWidgetCommand.Execute(definition.Type);
        Check(page.Widgets.Count == WidgetCatalog.Items.Count, "todos os componentes podem ser adicionados");
        page.Select(page.Widgets.First(w => w.Widget.Type == WidgetType.Gauge));
        await Task.Delay(1500);
        await ShotAsync("editor");

        var before = page.Widgets.Count;
        page.DeleteWidgetCommand.Execute(null);
        page.UndoCommand.Execute(null);
        Check(page.Widgets.Count == before, "desfazer recupera o componente removido");
        page.Preview(page.Widgets[0], 10, 0, 8, 6);
        page.CommitPreview();
        Check(page.Widgets[0].X == 10 && page.CanUndo, "arrastar move o componente na grade");
        await Until(() => page.SaveText == "Tudo salvo", 5, "gravar automaticamente");
        page.UndoCommand.Execute(null);
        Check(page.Widgets[0].X == 0, "desfazer devolve o componente ao lugar");
        await Until(() => page.SaveText == "Tudo salvo", 5, "gravar o desfazer");
        page.FinishEditingCommand.Execute(null);
        await Task.Delay(1500);
        await ShotAsync("todos-os-componentes");
        var scroll = Descendants<ScrollViewer>(app.MainWindow!).Where(v => v.IsVisible).MaxBy(v => v.ScrollableHeight)!;
        for (var part = 2; scroll.VerticalOffset < scroll.ScrollableHeight; part++)
        {
            scroll.PageDown();
            await Task.Delay(500);
            await ShotAsync($"todos-os-componentes-{part}");
        }
        await page.ExportCommand.ExecuteAsync(null);
        await page.ImportCommand.ExecuteAsync(null);
        await Until(() => page.Dashboards.Count(d => d.Name == "Todos os componentes") == 2, 5, "exportar e importar um dashboard");
        page.FullScreenCommand.Execute(null);
        await ShotAsync("tela-cheia");
        Shell.EscapeCommand.Execute(null);
        Check(!Shell.IsFullScreen, "Esc sai da tela cheia");
    }

    private async Task HistoryAsync()
    {
        Shell.Navigate("history");
        await ShotAsync("historico-vazio");
        var page = (HistoryViewModel)Shell.Page!;
        foreach (var item in page.Sources.Where(s => s.Source.Variable.Type == VariableType.Analog).Take(2)) item.IsChecked = true;
        page.Sources.First(s => s.Source.Variable.Type == VariableType.Counter).IsChecked = true;
        await Until(() => page is { IsLoading: false, HasTrend: true, HasPeriods: true } && page.Rows.Count > 0, 20, "carregar o histórico");
        await Task.Delay(800);
        await ShotAsync("historico");
        page.Range = HistoryRange.Custom;
        (page.FromTime, page.ToTime) = ("23:00", "01:00");
        await page.LoadCommand.ExecuteAsync(null);
        Check(page.Errors["To"] is not null, "período invertido é recusado");
        await ShotAsync("historico-datas");
        page.Range = HistoryRange.Week;
        await Until(() => !page.IsLoading, 20, "carregar sete dias");
        page.ExportCommand.Execute(null);
        await ShotAsync("exportar");
        foreach (var format in Enum.GetValues<ExportFormat>())
        {
            if (Shell.Panel is null) page.ExportCommand.Execute(null);
            var export = (ExportPanel)Shell.Panel!;
            export.Kind = format == ExportFormat.Pdf ? ReportKind.Production : ReportKind.Records;
            export.Format = format;
            await export.SaveCommand.ExecuteAsync(null);
            Check(Shell.Panel is null, $"exportar em {format}");
        }
    }

    private async Task AlarmsAsync()
    {
        Shell.Navigate("alarms");
        await ShotAsync("alarmes-pendentes");
        var page = (AlarmsViewModel)Shell.Page!;
        page.Tab = AlarmTab.History;
        await ShotAsync("alarmes-ocorrencias");
        page.Tab = AlarmTab.Rules;
        await Until(() => page.Rules.Count > 0, 10, "listar as regras");
        await ShotAsync("alarmes-regras");
        page.AddRuleCommand.Execute(null);
        var panel = (AlarmRulePanel)Shell.Panel!;
        panel.Type = AlarmType.StateChange;
        panel.Variable = panel.Variables.FirstOrDefault();
        await ShotAsync("novo-alarme");
        var count = page.Rules.Count;
        await panel.SaveCommand.ExecuteAsync(null);
        await Until(() => page.Rules.Count == count + 1, 5, "criar um alarme");
    }

    private async Task SettingsAsync()
    {
        Shell.Navigate("settings");
        foreach (var entry in ((SettingsViewModel)Shell.Page!).Entries.ToList())
        {
            await SettingAsync(entry.Title, section => section switch
            {
                BackupSection backup => CreateBackupAsync(backup),
                DatabaseSection database => RunCleanupAsync(database),
                _ => Task.CompletedTask
            });
        }
        var users = (SettingsViewModel)Shell.Page!;
        users.Selected = users.Entries.First(e => e.Title == "Usuários");
        await Until(() => users.Section is UsersSection, 5, "abrir usuários");
        ((UsersSection)users.Section!).AddCommand.Execute(null);
        await ShotAsync("novo-usuario");
        Shell.ClosePanel();

        async Task CreateBackupAsync(BackupSection backup)
        {
            await backup.CreateCommand.ExecuteAsync(null);
            Check(backup.Files.Count > 0, "criar um backup");
        }

        async Task RunCleanupAsync(DatabaseSection database)
        {
            var cleanup = database.CleanupCommand.ExecuteAsync(null);
            Shell.Confirm!.AcceptCommand.Execute(null);
            await cleanup;
        }
    }

    private async Task DarkAsync()
    {
        Shell.Navigate("settings", "Aparência");
        await Until(() => ((SettingsViewModel)Shell.Page!).Section is AppearanceSection, 5, "abrir aparência");
        ((AppearanceSection)((SettingsViewModel)Shell.Page!).Section!).Theme = AppTheme.Dark;
        await ShotAsync("escuro-configuracoes");
        foreach (var page in new[] { "overview", "dashboards", "monitoring" })
        {
            Shell.Navigate(page);
            await Task.Delay(1500);
            await ShotAsync("escuro-" + page);
        }
        Shell.ToggleMenuCommand.Execute(null);
        app.MainWindow!.Width = 980;
        Shell.Navigate("dashboards");
        await Task.Delay(1500);
        await ShotAsync("escuro-menu-recolhido");
    }

    private async Task SettingAsync(string title, Func<SettingsSection, Task> act)
    {
        var page = (SettingsViewModel)Shell.Page!;
        page.Selected = page.Entries.First(e => e.Title == title);
        var previous = page.Section;
        await Task.Delay(400);
        await Until(() => page.Section is not null, 5, $"abrir {title}");
        _ = previous;
        await act(page.Section!);
        await ShotAsync("config-" + title.ToLowerInvariant().Replace(' ', '-'));
    }

    // Apoio ----------------------------------------------------------------------------------------------

    private async Task ShotAsync(string name)
    {
        await Task.Delay(700);
        await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var window = app.MainWindow!;
        var root = (FrameworkElement)window.Content;
        const double scale = 1.5;
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var area = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            dc.DrawRectangle(window.Background, null, area);
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area }, null, area);
        }
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        await using (var file = File.Create(Path.Combine(output, $"{++_shot:00}-{name}.png"))) encoder.Save(file);
        Console.WriteLine($"  tela: {name}");
        foreach (var error in bindings.Take()) Fail($"binding em {name}: {error}");
        foreach (var toast in Shell.Toasts.Where(t => t.Message.StartsWith("Algo não saiu", StringComparison.Ordinal)).ToList())
        {
            Fail($"erro inesperado em {name}, veja o log");
            Shell.DismissToastCommand.Execute(toast);
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var inner in Descendants<T>(child)) yield return inner;
        }
    }

    private void Check(bool condition, string what)
    {
        if (condition) Console.WriteLine($"  ok: {what}");
        else Fail(what);
    }

    private void Fail(string what)
    {
        Failures.Add(what);
        Console.WriteLine($"  FALHA: {what}");
    }

    private static async Task Until(Func<bool> condition, int seconds, string what)
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            if (condition()) return;
            await Task.Delay(100);
        }
        throw new TimeoutException($"Tempo esgotado ao {what}.");
    }
}
