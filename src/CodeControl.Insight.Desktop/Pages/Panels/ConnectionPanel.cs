using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages.Panels;

/// <summary>Conexão com um broker MQTT de terceiros.</summary>
public sealed partial class ConnectionPanel : PanelViewModel
{
    private readonly ConfigurationService _configuration;
    private readonly ICommunicationService _communication;
    private readonly ExternalConnection _original;
    private readonly bool _isNew;

    public ConnectionPanel(IShell shell, ConfigurationService configuration, ICommunicationService communication, ExternalConnection? connection) : base(shell)
    {
        (_configuration, _communication, _isNew) = (configuration, communication, connection is null);
        var c = _original = connection ?? new ExternalConnection();
        (Name, IsEnabled, Host, Port, UserName, ClientId) = (c.Name, c.Enabled, c.Host, c.Port.ToString(), c.UserName, c.ClientId);
        (UseTls, KeepAlive, Qos, BaseTopic) = (c.UseTls, c.KeepAliveSeconds.ToString(), c.Qos, c.BaseTopic);
        Password = c.PasswordProtected.Length > 0 ? configuration.Reveal(c.PasswordProtected) : "";
    }

    public override string Title => _isNew ? "Nova conexão externa" : "Editar conexão externa";
    public IReadOnlyList<int> QosValues { get; } = [0, 1, 2];

    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial bool IsEnabled { get; set; }
    [ObservableProperty] public partial string Host { get; set; }
    [ObservableProperty] public partial string Port { get; set; }
    [ObservableProperty] public partial string UserName { get; set; }
    [ObservableProperty] public partial string Password { get; set; }
    [ObservableProperty] public partial string ClientId { get; set; }
    [ObservableProperty] public partial bool UseTls { get; set; }
    [ObservableProperty] public partial string KeepAlive { get; set; }
    [ObservableProperty] public partial int Qos { get; set; }
    [ObservableProperty] public partial string BaseTopic { get; set; }
    [ObservableProperty] public partial ConnectionTestResult? TestResult { get; private set; }

    partial void OnUseTlsChanged(bool value)
    {
        // Acompanha a porta padrão, sem mexer em uma porta escolhida pela pessoa.
        if (Port == (value ? "1883" : "8883")) Port = value ? "8883" : "1883";
    }

    private ExternalConnection Read()
    {
        var reader = new FormReader();
        var (port, keepAlive) = (reader.Integer("Port", Port), reader.Integer("KeepAliveSeconds", KeepAlive));
        reader.ThrowIfInvalid();
        return _original with
        {
            Name = Name, Enabled = IsEnabled, Host = Host, Port = port, UserName = UserName, ClientId = ClientId, UseTls = UseTls, KeepAliveSeconds = keepAlive, Qos = Qos, BaseTopic = BaseTopic
        };
    }

    [RelayCommand]
    private async Task TestAsync()
    {
        TestResult = null;
        await RunAsync(async () =>
        {
            var value = ConfigurationService.Normalize(Read());
            var errors = ConfigurationService.ValidateConnection(value).Where(e => e.Field != "Name").ToList();
            if (errors.Count > 0) throw new ValidationException(errors);
            TestResult = await _communication.TestAsync(value, Password, CancellationToken.None);
        });
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (await RunAsync(() => _configuration.SaveConnectionAsync(Read(), Password), "Conexão salva.")) Shell.ClosePanel();
    }
}
