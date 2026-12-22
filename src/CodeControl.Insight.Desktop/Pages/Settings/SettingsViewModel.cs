using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;

namespace CodeControl.Insight.Desktop.Pages;

/// <summary>Uma das áreas de Configurações.</summary>
public abstract class SettingsSection(IShell shell) : ViewModel(shell)
{
    public abstract Task LoadAsync();
    public virtual void Tick(DateTime nowUtc) { }
}

public sealed record SettingsEntry(string Title, string Icon, Func<SettingsSection> Create);

public sealed partial class SettingsViewModel : PageViewModel
{
    public SettingsViewModel(IShell shell, IServiceProvider services, SessionService session, RuntimeMode mode) : base(shell)
    {
        var entries = new List<SettingsEntry>();
        // Operadores e visualizadores ajustam somente a própria aparência.
        if (session.Can(Permission.Configure))
        {
            entries.AddRange(
            [
                Entry<CommunicationSection>("Comunicação MQTT", "Wifi"),
                Entry<AcquisitionSection>("Aquisição e turnos", "Clock"),
                Entry<DatabaseSection>("Banco de dados", "Database"),
                Entry<UsersSection>("Usuários", "People")
            ]);
        }
        entries.Add(Entry<AppearanceSection>("Aparência", "PaintBrush"));
        if (session.Can(Permission.Configure))
        {
            entries.AddRange([Entry<BackupSection>("Backup", "Archive"), Entry<LicenseSection>("Licenciamento", "Key"), Entry<DiagnosticsSection>("Diagnóstico", "Stethoscope")]);
            if (mode.IsDemo) entries.Add(Entry<SimulatorSection>("Simulador", "Beaker"));
        }
        Entries = entries;
        Selected = entries[0];

        SettingsEntry Entry<T>(string title, string icon) where T : SettingsSection => new(title, icon, () => ActivatorUtilities.CreateInstance<T>(services));
    }

    public override string Title => "Configurações";
    public IReadOnlyList<SettingsEntry> Entries { get; }

    [ObservableProperty] public partial SettingsEntry? Selected { get; set; }
    [ObservableProperty] public partial SettingsSection? Section { get; private set; }

    partial void OnSelectedChanged(SettingsEntry? value)
    {
        if (value is not null) _ = OpenAsync(value);
    }

    public override Task EnterAsync(object? argument)
    {
        if (argument is string title) Selected = Entries.FirstOrDefault(e => e.Title == title) ?? Selected;
        return Section?.LoadAsync() ?? Task.CompletedTask;
    }

    private async Task OpenAsync(SettingsEntry entry)
    {
        var section = entry.Create();
        try
        {
            await section.LoadAsync();
            if (ReferenceEquals(Selected, entry)) Section = section;
        }
        catch (Exception ex)
        {
            Shell.Report(ex);
        }
    }

    public override void Tick(DateTime nowUtc) => Section?.Tick(nowUtc);
}
