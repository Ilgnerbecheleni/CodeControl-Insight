using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Desktop.Mvvm;
using CodeControl.Insight.Domain;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Shell;

/// <summary>Entrada no sistema e criação do administrador no primeiro acesso.</summary>
public sealed partial class LoginViewModel(IShell shell, SessionService session, UserService users, IDesktop desktop) : ViewModel(shell)
{
    [ObservableProperty] public partial bool IsFirstRun { get; private set; }
    [ObservableProperty] public partial string DisplayName { get; set; } = "";
    [ObservableProperty] public partial string UserName { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string PasswordAgain { get; set; } = "";
    [ObservableProperty] public partial string? Message { get; private set; }

    public async Task PrepareAsync() => IsFirstRun = !await Task.Run(() => session.HasUsersAsync());

    [RelayCommand]
    private async Task EnterAsync()
    {
        Message = null;
        await RunAsync(async () =>
        {
            try
            {
                if (IsFirstRun)
                {
                    if (Password != PasswordAgain) throw new ValidationException([new("PasswordAgain", "As senhas não são iguais.")]);
                    await users.CreateFirstAdministratorAsync(DisplayName, UserName, Password);
                }
                else
                {
                    await session.LoginAsync(UserName, Password);
                }
            }
            catch (DomainException ex) when (ex is not ValidationException)
            {
                Message = ex.Message;
            }
        });
    }

    [RelayCommand]
    private void OpenDemo() => desktop.Restart("--demo");
}
