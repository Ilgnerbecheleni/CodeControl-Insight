using System.Diagnostics;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Desktop;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Infrastructure.Hosting;
using CodeControl.Insight.UiTour;
using Microsoft.Extensions.DependencyInjection;

// Uso: CodeControl.Insight.UiTour <demo|first-run> <pasta das imagens> [só esta etapa]
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var isDemo = args[0] == "demo";
        var output = Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName;
        var data = Path.Combine(Path.GetTempPath(), "insight-tour-" + Guid.NewGuid().ToString("N"));

        var bindings = new BindingErrors();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindings);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;

        var desktop = new FakeDesktop(output);
        var app = new App
        {
            Options = new InsightHostOptions(data, isDemo),
            ConfigureServices = services =>
            {
                services.AddSingleton<IDesktop>(desktop);
                // O Wine, usado para ver as telas fora do Windows, não implementa o PBKDF2 do sistema.
                if (Environment.GetEnvironmentVariable("INSIGHT_TOUR_WINE") == "1") services.AddSingleton<IPasswordHasher, WineHasher>();
            }
        };
        app.InitializeComponent();
        var tour = new Tour(app, output, bindings, args.ElementAtOrDefault(2));
        app.Dispatcher.InvokeAsync(() => tour.RunAsync(isDemo));
        app.Run();

        try
        {
            if (tour.Failures.Count > 0)
                foreach (var log in Directory.GetFiles(Path.Combine(data, "Logs"))) File.Copy(log, Path.Combine(output, Path.GetFileName(log)), overwrite: true);
            Directory.Delete(data, recursive: true);
        }
        catch (IOException)
        {
            // Pasta temporária: o sistema limpa depois.
        }
        return tour.Failures.Count == 0 ? 0 : 1;
    }
}
