using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Desktop.Controls;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Desktop.Pages.Panels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages;

public sealed record LinkLine(ExternalConnection Connection, string Status, StatusKind Kind, string Detail)
{
    public string Name => Connection.Name;
    public string Address => $"{Connection.Host}:{Connection.Port}";
}

public sealed partial class CommunicationSection(IShell shell, ConfigurationService configuration, ICommunicationService communication, INetworkInfo network, IDesktop desktop) : SettingsSection(shell)
{
    [ObservableProperty] public partial bool IsEnabled { get; set; }
    [ObservableProperty] public partial string Port { get; set; } = "";
    [ObservableProperty] public partial string UserName { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial BrokerListenMode ListenMode { get; set; }
    [ObservableProperty] public partial Option<string>? Address { get; set; }
    [ObservableProperty] public partial bool UseTls { get; set; }
    [ObservableProperty] public partial string CertificatePath { get; set; } = "";
    [ObservableProperty] public partial string CertificatePassword { get; set; } = "";

    [ObservableProperty] public partial IReadOnlyList<Option<string>> Addresses { get; private set; } = [];
    [ObservableProperty] public partial string ConnectAddress { get; private set; } = "";
    [ObservableProperty] public partial string StatusText { get; private set; } = "";
    [ObservableProperty] public partial StatusKind Status { get; private set; }
    [ObservableProperty] public partial string StatusDetail { get; private set; } = "";
    [ObservableProperty] public partial ConnectionTestResult? TestResult { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<LinkLine> Connections { get; private set; } = [];

    public override Task LoadAsync()
    {
        var broker = configuration.Get<InternalBrokerSettings>();
        var local = network.LocalAddresses();
        Addresses = [new("", "Todas as redes privadas"), .. local.Select(a => new Option<string>(a.Address, $"{a.Address} ({a.Adapter})"))];
        (IsEnabled, Port, UserName, ListenMode, UseTls, CertificatePath) = (broker.Enabled, broker.Port.ToString(), broker.UserName, broker.ListenMode, broker.UseTls, broker.CertificatePath);
        Password = configuration.Reveal(broker.PasswordProtected);
        CertificatePassword = configuration.Reveal(broker.CertificatePasswordProtected);
        Address = Addresses.FirstOrDefault(a => a.Value == broker.ListenAddress) ?? Addresses[0];
        var host = broker.ListenMode == BrokerListenMode.ThisComputer ? "127.0.0.1" : broker.ListenAddress.Length > 0 ? broker.ListenAddress : local.FirstOrDefault()?.Address ?? "127.0.0.1";
        ConnectAddress = $"{host}:{broker.Port}";
        UpdateStatus();
        return Task.CompletedTask;
    }

    public override void Tick(DateTime nowUtc) => UpdateStatus();

    private void UpdateStatus()
    {
        var links = communication.Links;
        var broker = links.FirstOrDefault(l => l.Id == Guid.Empty);
        (StatusText, Status) = Describe(broker?.State);
        StatusDetail = broker?.Detail ?? "";
        var lines = configuration.Get<ExternalConnectionsSettings>().Connections.Select(c =>
        {
            var link = links.FirstOrDefault(l => l.Id == c.Id);
            var (text, kind) = c.Enabled ? Describe(link?.State) : ("Desativada", StatusKind.Neutral);
            return new LinkLine(c, text, kind, c.Enabled ? link?.Detail ?? "" : "");
        }).ToList();
        if (!lines.SequenceEqual(Connections)) Connections = lines;
    }

    private static (string, StatusKind) Describe(LinkState? state) => state switch
    {
        LinkState.Connected => ("Ativo", StatusKind.Good),
        LinkState.Connecting => ("Conectando", StatusKind.Warning),
        LinkState.Failed => ("Falha", StatusKind.Danger),
        _ => ("Desativado", StatusKind.Neutral)
    };

    private InternalBrokerSettings Read()
    {
        var reader = new FormReader();
        var port = reader.Integer("Port", Port);
        reader.ThrowIfInvalid();
        return configuration.Get<InternalBrokerSettings>() with
        {
            Enabled = IsEnabled, Port = port, UserName = UserName, ListenMode = ListenMode, UseTls = UseTls, CertificatePath = CertificatePath.Trim(),
            ListenAddress = ListenMode == BrokerListenMode.LocalNetwork ? Address?.Value ?? "" : ""
        };
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (await RunAsync(() => configuration.SaveBrokerAsync(Read(), Password, CertificatePassword), "Broker interno atualizado.")) await LoadAsync();
    }

    [RelayCommand]
    private Task TestAsync() => RunAsync(async () => TestResult = await communication.TestInternalAsync(Read(), CancellationToken.None));

    [RelayCommand] private void NewPassword() => Password = ConfigurationService.GeneratePassword();
    [RelayCommand] private void Copy(string text) => Shell.Toast(desktop.Copy(text) ? "Copiado." : "Não foi possível copiar agora. Tente novamente.", ToastKind.Info);
    [RelayCommand] private void PickCertificate() => CertificatePath = desktop.AskOpen("Escolher certificado", "Certificado (*.pfx;*.p12)|*.pfx;*.p12") ?? CertificatePath;
    [RelayCommand] private void AddConnection() => Shell.OpenPanel(new ConnectionPanel(Shell, configuration, communication, null));
    [RelayCommand] private void EditConnection(LinkLine line) => Shell.OpenPanel(new ConnectionPanel(Shell, configuration, communication, line.Connection));

    [RelayCommand]
    private async Task DeleteConnectionAsync(LinkLine line)
    {
        if (!await Shell.ConfirmAsync(new("Excluir a conexão?", $"As placas que chegam por \"{line.Name}\" deixam de ser recebidas.", "Excluir", true))) return;
        await RunAsync(() => configuration.DeleteConnectionAsync(line.Connection), "Conexão excluída.");
    }
}
