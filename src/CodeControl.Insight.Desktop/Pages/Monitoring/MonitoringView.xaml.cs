using System.Windows;
using System.Windows.Input;
using CodeControl.Insight.Desktop.Mvvm;

namespace CodeControl.Insight.Desktop.Pages;

public partial class MonitoringView
{
    public MonitoringView() => InitializeComponent();

    private void OnOpen(object sender, MouseButtonEventArgs e) => Open((e.OriginalSource as FrameworkElement)?.DataContext as VariableItem);

    private void OnTableKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is System.Windows.Controls.Button) return;
        e.Handled = true;
        Open(Table.SelectedItem as VariableItem);
    }

    private void Open(VariableItem? item) => ((MonitoringViewModel)DataContext).OpenCommand.Execute(item);
}
