using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Devices;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Devices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages.Panels;

/// <summary>Dispositivo que receberá a placa. Nulo cria um novo.</summary>
public sealed record BoardTarget(Device? Device);

public sealed record BoardItem(InfoFrame Info)
{
    public string HardwareId => Info.HardwareId;
    public string Detail => string.IsNullOrEmpty(Info.Firmware) ? Info.Model : $"{Info.Model} · firmware {Info.Firmware}";
    public bool RequiresCode => Info.RequiresCode;
    public bool CanIdentify => Info.Can(DeviceCapability.Identify);
}

/// <summary>Lista as placas encontradas na rede e conclui o cadastro com nome e local.</summary>
public sealed partial class BoardPanel(IShell shell, DeviceService service, BoardTarget target) : PanelViewModel(shell)
{
    private DateTime _nextSearch;
    private bool _searching;

    public bool IsNew => target.Device is null;
    public override string Title => IsNew ? "Adicionar dispositivo" : "Associar placa";
    public override string Subtitle => target.Device is { } d ? $"{d.Name} · {d.Location}" : "Escolha a placa e diga onde ela está instalada.";

    [ObservableProperty] public partial IReadOnlyList<BoardItem> Boards { get; private set; } = [];
    [ObservableProperty] public partial BoardItem? Selected { get; set; }
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Location { get; set; } = "";
    [ObservableProperty] public partial string Code { get; set; } = "";
    [ObservableProperty] public partial bool IsIdentifying { get; private set; }

    public string SaveText => IsNew ? Selected is null ? "Cadastrar sem placa" : "Associar e cadastrar" : "Associar placa";

    partial void OnSelectedChanged(BoardItem? value) => OnPropertyChanged(nameof(SaveText));

    /// <summary>Leitores de QR funcionam como teclado: se a etiqueta for lida no campo, a placa é escolhida sozinha.</summary>
    partial void OnCodeChanged(string value)
    {
        if (!PairingToken.TryParse(value, out var token)) return;
        Selected = Boards.FirstOrDefault(b => b.HardwareId == token!.HardwareId) ?? Selected;
        Code = token!.Code ?? "";
    }

    public override void Tick(DateTime nowUtc)
    {
        if (nowUtc < _nextSearch || _searching || IsBusy) return;
        _nextSearch = nowUtc.AddSeconds(2);
        _ = SearchAsync();
    }

    private async Task SearchAsync()
    {
        _searching = true;
        try
        {
            var boards = (await Task.Run(() => service.ListAvailableBoardsAsync())).Select(b => new BoardItem(b)).ToList();
            if (boards.Select(b => b.HardwareId).SequenceEqual(Boards.Select(b => b.HardwareId))) return;
            var selected = Selected?.HardwareId;
            Boards = boards;
            Selected = boards.FirstOrDefault(b => b.HardwareId == selected) ?? (boards.Count == 1 ? boards[0] : null);
        }
        catch (Exception ex)
        {
            Shell.Report(ex);
        }
        finally
        {
            _searching = false;
        }
    }

    [RelayCommand]
    private async Task IdentifyAsync(BoardItem board)
    {
        IsIdentifying = true;
        try
        {
            var done = await Task.Run(() => service.IdentifyAsync(board.HardwareId));
            Shell.Toast(done ? "O LED da placa está piscando." : "A placa não respondeu ao pedido de identificação.", done ? ToastKind.Info : ToastKind.Error);
        }
        finally
        {
            IsIdentifying = false;
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        Device? created = null;
        var board = Selected;
        var ok = await RunAsync(async () =>
        {
            if (target.Device is { } device)
            {
                if (board is null) throw new DomainException("Escolha uma placa da lista.");
                await service.PairAsync(device.Id, board.HardwareId, Code);
            }
            else
            {
                created = board is null
                    ? await service.CreateAsync(Name, Location)
                    : await service.CreateAndPairAsync(Name, Location, board.HardwareId, Code);
            }
        }, board is null ? "Dispositivo cadastrado. Associe a placa quando ela estiver ligada." : "Placa associada.");
        if (!ok) return;
        Shell.ClosePanel();
        if (created is not null) Shell.Navigate("devices", created.Id);
    }
}
