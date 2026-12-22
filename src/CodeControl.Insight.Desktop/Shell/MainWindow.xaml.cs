using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace CodeControl.Insight.Desktop.Shell;

public partial class MainWindow
{
    private readonly ShellViewModel _shell;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    private (WindowState State, WindowStyle Style, ResizeMode Resize) _normal;

    public MainWindow(ShellViewModel shell)
    {
        _shell = shell;
        DataContext = shell;
        InitializeComponent();
        shell.PropertyChanged += OnShellChanged;
        _timer.Tick += (_, _) => _shell.Tick();
        _timer.Start();
        // Com a janela minimizada não há o que redesenhar; a aquisição continua normalmente.
        StateChanged += (_, _) => _timer.IsEnabled = WindowState != WindowState.Minimized;
        Closed += (_, _) => _timer.Stop();
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ShellViewModel.IsFullScreen):
                ApplyFullScreen();
                break;
            case nameof(ShellViewModel.Panel) when _shell.Panel is not null:
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Drawer.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)));
                break;
            case nameof(ShellViewModel.Confirm) when _shell.Confirm is not null:
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => ConfirmCancel.Focus());
                break;
        }
    }

    private void ApplyFullScreen()
    {
        if (_shell.IsFullScreen)
        {
            _normal = (WindowState, WindowStyle, ResizeMode);
            // Precisa passar pelo estado normal para cobrir também a barra de tarefas.
            (WindowState, WindowStyle, ResizeMode) = (WindowState.Normal, WindowStyle.None, ResizeMode.NoResize);
            WindowState = WindowState.Maximized;
        }
        else if (WindowStyle == WindowStyle.None)
        {
            (WindowStyle, ResizeMode, WindowState) = (_normal.Style, _normal.Resize, _normal.State);
        }
    }

    private void OnScrimClick(object sender, MouseButtonEventArgs e) => _shell.ClosePanelCommand.Execute(null);
}
