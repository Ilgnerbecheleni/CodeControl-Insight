namespace CodeControl.Insight.Desktop.Shell;

public partial class LoginView
{
    public LoginView()
    {
        InitializeComponent();
        Loaded += (_, _) => UserBox.Focus();
    }
}
