using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CodeControl.Insight.Dashboards;
using CodeControl.Insight.Desktop.Controls;

namespace CodeControl.Insight.Desktop.Pages;

/// <summary>Traduz mouse e teclado em células da grade. As regras de posição ficam no ViewModel e no domínio.</summary>
public partial class DashboardsView
{
    private DashboardGrid? _grid;
    private Point _pressed;

    public DashboardsView() => InitializeComponent();

    private DashboardsViewModel Model => (DashboardsViewModel)DataContext;

    private void OnGridLoaded(object sender, RoutedEventArgs e) => _grid = (DashboardGrid)sender;

    private static WidgetViewModel WidgetOf(object sender) => (WidgetViewModel)((FrameworkElement)sender).DataContext;

    private void OnWidgetFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!ReferenceEquals(Model.Selected, WidgetOf(sender))) Model.Select(WidgetOf(sender));
    }

    private void OnDragStarted(object sender, DragStartedEventArgs e)
    {
        Model.Select(WidgetOf(sender));
        if (sender is Thumb { Focusable: true } thumb) thumb.Focus();
    }

    private void OnMoveDelta(object sender, DragDeltaEventArgs e) => Drag(sender, e, resize: false);
    private void OnResizeDelta(object sender, DragDeltaEventArgs e) => Drag(sender, e, resize: true);

    private void Drag(object sender, DragDeltaEventArgs e, bool resize)
    {
        if (_grid is null) return;
        var item = WidgetOf(sender);
        var w = item.Widget;
        // O Thumb mede a partir da própria posição, que muda quando o componente salta de célula: compensa o que já andou.
        var dx = e.HorizontalChange + (resize ? item.Width - w.Width : item.X - w.X) * _grid.CellWidth;
        var dy = e.VerticalChange + (resize ? item.Height - w.Height : item.Y - w.Y) * DashboardGrid.RowHeight;
        var (columns, rows) = ((int)Math.Round(dx / _grid.CellWidth), (int)Math.Round(dy / DashboardGrid.RowHeight));
        if (resize) Model.Preview(item, w.X, w.Y, w.Width + columns, w.Height + rows);
        else Model.Preview(item, w.X + columns, w.Y + rows, w.Width, w.Height);
    }

    private void OnDragCompleted(object sender, DragCompletedEventArgs e) => Model.CommitPreview();

    private void OnCanvasClick(object sender, MouseButtonEventArgs e) => Model.Select(null);

    private void OnPaletteDown(object sender, MouseButtonEventArgs e) => _pressed = e.GetPosition(this);

    private void OnPaletteMove(object sender, MouseEventArgs e)
    {
        var moved = e.GetPosition(this) - _pressed;
        if (e.LeftButton != MouseButtonState.Pressed || (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)) return;
        var definition = (WidgetDefinition)((FrameworkElement)sender).DataContext;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(typeof(WidgetType), definition.Type), DragDropEffects.Copy);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = Model.IsEditing && e.Data.GetDataPresent(typeof(WidgetType)) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (_grid is null || !Model.IsEditing || e.Data.GetData(typeof(WidgetType)) is not WidgetType type) return;
        var at = e.GetPosition(_grid);
        Model.AddWidgetAt(type, (int)(at.X / _grid.CellWidth), (int)(at.Y / DashboardGrid.RowHeight));
    }

    private void OnMore(object sender, RoutedEventArgs e)
    {
        // O menu fica fora da árvore visual e não herda o DataContext sozinho.
        var menu = MoreButton.ContextMenu!;
        (menu.DataContext, menu.PlacementTarget, menu.Placement, menu.IsOpen) = (DataContext, MoreButton, PlacementMode.Bottom, true);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (!Model.IsEditing || e.OriginalSource is TextBox or ComboBox or ComboBoxItem) return;
        var control = Keyboard.Modifiers == ModifierKeys.Control;
        var resize = Keyboard.Modifiers == ModifierKeys.Shift;
        var onWidget = e.OriginalSource is Thumb;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Z when control: Model.UndoCommand.Execute(null); break;
            case Key.Y when control: Model.RedoCommand.Execute(null); break;
            case Key.D when control: Model.DuplicateWidgetCommand.Execute(null); break;
            case Key.Delete when onWidget: Model.DeleteWidgetCommand.Execute(null); break;
            case Key.Left when onWidget: Model.Nudge(-1, 0, resize); break;
            case Key.Right when onWidget: Model.Nudge(1, 0, resize); break;
            case Key.Up when onWidget: Model.Nudge(0, -1, resize); break;
            case Key.Down when onWidget: Model.Nudge(0, 1, resize); break;
            default: e.Handled = false; break;
        }
    }
}

/// <summary>Ícone de cada componente na paleta.</summary>
public sealed class WidgetIconExtension : ConverterExtension
{
    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => WpfApplication.Current.TryFindResource("Icon." + value switch
    {
        WidgetType.NumericValue => "Number",
        WidgetType.DigitalState => "Toggle",
        WidgetType.Gauge => "Gauge",
        WidgetType.LevelBar => "Level",
        WidgetType.Tank => "Drop",
        WidgetType.Thermometer => "Temperature",
        WidgetType.Counter => "Counter",
        WidgetType.HourMeter => "Timer",
        WidgetType.LineChart => "LineChart",
        WidgetType.BarChart => "List",
        WidgetType.ProductionChart => "BarChart",
        WidgetType.GoalProgress => "Target",
        WidgetType.VariableTable => "Table",
        WidgetType.AlarmList => "Alert",
        WidgetType.Text => "TextT",
        WidgetType.Separator => "Line",
        _ => "Percent"
    });
}
