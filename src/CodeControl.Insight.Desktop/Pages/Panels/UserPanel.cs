using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages.Panels;

/// <summary>Usuário a editar (nulo cria um novo) e o que fazer quando o painel fechar.</summary>
public sealed record UserTarget(User? User, Action Closed);

public sealed partial class UserPanel(IShell shell, UserService service, UserTarget target) : PanelViewModel(shell)
{
    public bool IsNew => target.User is null;
    public override string Title => IsNew ? "Novo usuário" : "Editar usuário";
    public string PasswordLabel => IsNew ? "Senha" : "Nova senha";
    public string? PasswordHelp => IsNew ? null : "Deixe em branco para manter a senha atual.";

    [ObservableProperty] public partial string DisplayName { get; set; } = target.User?.DisplayName ?? "";
    [ObservableProperty] public partial string UserName { get; set; } = target.User?.UserName ?? "";
    [ObservableProperty] public partial UserRole Role { get; set; } = target.User?.Role ?? UserRole.Operator;
    [ObservableProperty] public partial bool IsActive { get; set; } = target.User?.IsActive ?? true;
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string PasswordAgain { get; set; } = "";

    [RelayCommand]
    private async Task SaveAsync()
    {
        var ok = await RunAsync(() => Password != PasswordAgain
            ? throw new ValidationException([new("PasswordAgain", "As senhas não são iguais.")])
            : service.SaveAsync(target.User, DisplayName, UserName, Role, IsActive, Password), "Usuário salvo.");
        if (ok) Shell.ClosePanel();
    }

    public override void Closed() => target.Closed();
}
