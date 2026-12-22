using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CodeControl.Insight.Dashboards;

namespace CodeControl.Insight.Desktop.Controls;

/// <summary>
/// Grade de 24 colunas que acompanha a largura da janela. Em telas estreitas, fora da edição, os componentes
/// são reorganizados com o dobro da largura para continuarem legíveis.
/// </summary>
public sealed class DashboardGrid : Panel
{
    public const double RowHeight = 36;
    private const double NarrowWidth = 760;

    public static readonly DependencyProperty XProperty = Cell("X", 0);
    public static readonly DependencyProperty YProperty = Cell("Y", 0);
    public static readonly DependencyProperty ColumnsProperty = Cell("Columns", 4);
    public static readonly DependencyProperty RowsProperty = Cell("Rows", 4);
    public static readonly DependencyProperty IsEditingProperty = DependencyProperty.Register(nameof(IsEditing), typeof(bool), typeof(DashboardGrid),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(nameof(LineBrush), typeof(Brush), typeof(DashboardGrid), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsEditing { get => (bool)GetValue(IsEditingProperty); set => SetValue(IsEditingProperty, value); }
    public Brush? LineBrush { get => (Brush?)GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }
    public double CellWidth => ActualWidth / GridLayout.Columns;

    public static int GetX(DependencyObject o) => (int)o.GetValue(XProperty);
    public static void SetX(DependencyObject o, int value) => o.SetValue(XProperty, value);
    public static int GetY(DependencyObject o) => (int)o.GetValue(YProperty);
    public static void SetY(DependencyObject o, int value) => o.SetValue(YProperty, value);
    public static int GetColumns(DependencyObject o) => (int)o.GetValue(ColumnsProperty);
    public static void SetColumns(DependencyObject o, int value) => o.SetValue(ColumnsProperty, value);
    public static int GetRows(DependencyObject o) => (int)o.GetValue(RowsProperty);
    public static void SetRows(DependencyObject o, int value) => o.SetValue(RowsProperty, value);

    private static DependencyProperty Cell(string name, int value) => DependencyProperty.RegisterAttached(name, typeof(int), typeof(DashboardGrid),
        new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 1000 : available.Width;
        var bottom = 0d;
        foreach (var (child, rect) in Layout(width))
        {
            child.Measure(rect.Size);
            bottom = Math.Max(bottom, rect.Bottom);
        }
        return new Size(width, bottom + (IsEditing ? RowHeight * 8 : 0));
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var (child, rect) in Layout(final.Width)) child.Arrange(rect);
        return final;
    }

    private IEnumerable<(UIElement, Rect)> Layout(double width)
    {
        var cell = width / GridLayout.Columns;
        var children = InternalChildren.Cast<UIElement>();
        if (IsEditing || width >= NarrowWidth)
        {
            foreach (var child in children) yield return (child, new Rect(GetX(child) * cell, GetY(child) * RowHeight, GetColumns(child) * cell, GetRows(child) * RowHeight));
            yield break;
        }
        int x = 0, y = 0, tallest = 0;
        foreach (var child in children.OrderBy(GetY).ThenBy(GetX))
        {
            var columns = Math.Min(GridLayout.Columns, GetColumns(child) * 2);
            if (x + columns > GridLayout.Columns) (x, y, tallest) = (0, y + tallest, 0);
            yield return (child, new Rect(x * cell, y * RowHeight, columns * cell, GetRows(child) * RowHeight));
            x += columns;
            tallest = Math.Max(tallest, GetRows(child));
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (!IsEditing || LineBrush is null) return;
        var pen = new Pen(LineBrush, 0.5);
        for (var i = 0; i <= GridLayout.Columns; i++) dc.DrawLine(pen, new Point(i * CellWidth, 0), new Point(i * CellWidth, ActualHeight));
        for (var y = 0d; y <= ActualHeight; y += RowHeight) dc.DrawLine(pen, new Point(0, y), new Point(ActualWidth, y));
    }
}

/// <summary>Escolhe o desenho do componente pelo tipo, buscando o recurso <c>Widget.{Tipo}</c>.</summary>
public sealed class WidgetTemplateSelector : DataTemplateSelector
{
    public override DataTemplate? SelectTemplate(object? item, DependencyObject container) =>
        item is Pages.WidgetViewModel widget ? (DataTemplate)((FrameworkElement)container).FindResource(widget.TemplateKey) : null;
}
