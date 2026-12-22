using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace CodeControl.Insight.Desktop.Controls;

public enum AnalogShape
{
    Gauge,
    Level,
    Tank,
    Thermometer
}

/// <summary>Desenha medidor, barra, reservatório e termômetro. Sem leitura atual, só a escala aparece.</summary>
public sealed class AnalogVisual : FrameworkElement
{
    public static readonly DependencyProperty ShapeProperty = Register(nameof(Shape), typeof(AnalogShape), AnalogShape.Gauge);
    public static readonly DependencyProperty ValueProperty = Register(nameof(Value), typeof(double?), null);
    public static readonly DependencyProperty MinimumProperty = Register(nameof(Minimum), typeof(double), 0d);
    public static readonly DependencyProperty MaximumProperty = Register(nameof(Maximum), typeof(double), 100d);
    public static readonly DependencyProperty LowProperty = Register(nameof(Low), typeof(double?), null);
    public static readonly DependencyProperty HighProperty = Register(nameof(High), typeof(double?), null);
    public static readonly DependencyProperty FillProperty = Register(nameof(Fill), typeof(Brush), null);
    public static readonly DependencyProperty TrackProperty = Register(nameof(Track), typeof(Brush), null);
    public static readonly DependencyProperty WarningProperty = Register(nameof(Warning), typeof(Brush), null);
    public static readonly DependencyProperty TextBrushProperty = Register(nameof(TextBrush), typeof(Brush), null);

    public AnalogShape Shape { get => (AnalogShape)GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }
    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double? Low { get => (double?)GetValue(LowProperty); set => SetValue(LowProperty, value); }
    public double? High { get => (double?)GetValue(HighProperty); set => SetValue(HighProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush? Warning { get => (Brush?)GetValue(WarningProperty); set => SetValue(WarningProperty, value); }
    public Brush? TextBrush { get => (Brush?)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }

    private static DependencyProperty Register(string name, Type type, object? value) =>
        DependencyProperty.Register(name, type, typeof(AnalogVisual), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    private double Fraction(double value) => Maximum > Minimum ? Math.Clamp((value - Minimum) / (Maximum - Minimum), 0, 1) : 0;

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 20 || ActualHeight < 10) return;
        switch (Shape)
        {
            case AnalogShape.Gauge: DrawGauge(dc); break;
            case AnalogShape.Level: DrawLevel(dc); break;
            case AnalogShape.Tank: DrawTank(dc); break;
            default: DrawThermometer(dc); break;
        }
    }

    private void DrawGauge(DrawingContext dc)
    {
        const double start = 150, sweep = 240;
        // O arco vai de 150° a 390°, então ocupa 1,5 raio de altura abaixo do topo.
        var radius = Math.Max(10, Math.Min(ActualWidth / 2 - 6, (ActualHeight - 20) / 1.5));
        var thickness = Math.Clamp(radius * 0.16, 7, 18);
        radius -= thickness / 2;
        var center = new Point(ActualWidth / 2, radius + thickness / 2 + 3 + Math.Max(0, (ActualHeight - 20 - 1.5 * (radius + thickness / 2)) / 2));
        Arc(0, 1, Track, thickness);
        if (Low is { } low) Arc(0, Fraction(low), Warning, 3, radius - thickness / 2 - 4);
        if (High is { } high) Arc(Fraction(high), 1, Warning, 3, radius - thickness / 2 - 4);
        if (Value is { } value) Arc(0, Math.Max(0.004, Fraction(value)), Fill, thickness);
        if (radius < 45) return; // pequeno demais para os números da escala
        Label(dc, Format(Minimum), new Point(PointAt(0, radius).X, PointAt(0, radius).Y + thickness / 2 + 2), TextAlignment.Center);
        Label(dc, Format(Maximum), new Point(PointAt(1, radius).X, PointAt(1, radius).Y + thickness / 2 + 2), TextAlignment.Center);

        Point PointAt(double fraction, double r)
        {
            var angle = (start + sweep * fraction) * Math.PI / 180;
            return new Point(center.X + r * Math.Cos(angle), center.Y + r * Math.Sin(angle));
        }

        void Arc(double from, double to, Brush? brush, double width, double? at = null)
        {
            if (to <= from || brush is null) return;
            var r = at ?? radius;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(PointAt(from, r), false, false);
                g.ArcTo(PointAt(to, r), new Size(r, r), 0, (to - from) * sweep > 180, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geometry);
        }
    }

    private void DrawLevel(DrawingContext dc)
    {
        var height = Math.Clamp(ActualHeight - 22, 8, 26);
        var area = new Rect(0, 0, ActualWidth, height);
        dc.DrawRoundedRectangle(Track, null, area, 4, 4);
        if (Value is { } value) dc.DrawRoundedRectangle(Fill, null, new Rect(0, 0, Math.Max(4, ActualWidth * Fraction(value)), height), 4, 4);
        foreach (var limit in Limits()) dc.DrawRectangle(Warning, null, new Rect(ActualWidth * Fraction(limit) - 1, -2, 2, height + 4));
        Label(dc, Format(Minimum), new Point(0, height + 3), TextAlignment.Left);
        Label(dc, Format(Maximum), new Point(ActualWidth, height + 3), TextAlignment.Right);
    }

    private void DrawTank(DrawingContext dc)
    {
        const double scale = 40;
        var width = Math.Clamp(ActualWidth - scale, 24, ActualHeight * 0.9);
        var left = (ActualWidth - width - scale) / 2;
        var area = new Rect(left, 2, width, ActualHeight - 4);
        dc.DrawRoundedRectangle(Track, null, area, 8, 8);
        if (Value is { } value)
        {
            var level = area.Height * Fraction(value);
            dc.PushClip(new RectangleGeometry(area, 8, 8));
            dc.DrawRectangle(Fill, null, new Rect(area.Left, area.Bottom - level, area.Width, level));
            dc.Pop();
        }
        foreach (var limit in Limits()) dc.DrawRectangle(Warning, null, new Rect(area.Left, area.Bottom - area.Height * Fraction(limit) - 1, area.Width, 2));
        Ticks(dc, area.Right + 6, area.Top, area.Height);
    }

    private void DrawThermometer(DrawingContext dc)
    {
        const double bulb = 13, tube = 12;
        var x = ActualWidth / 2 - 12;
        var area = new Rect(x - tube / 2, 4, tube, Math.Max(10, ActualHeight - bulb * 2 - 8));
        var center = new Point(x, area.Bottom + bulb - 3);
        dc.DrawRoundedRectangle(Track, null, area, tube / 2, tube / 2);
        dc.DrawEllipse(Value is null ? Track : Fill, null, center, bulb, bulb);
        if (Value is { } value)
        {
            var level = area.Height * Fraction(value);
            dc.DrawRoundedRectangle(Fill, null, new Rect(area.Left + 2.5, area.Bottom - level, tube - 5, level + 6), 3, 3);
        }
        foreach (var limit in Limits()) dc.DrawRectangle(Warning, null, new Rect(area.Left - 4, area.Bottom - area.Height * Fraction(limit) - 1, tube + 8, 2));
        Ticks(dc, area.Right + 8, area.Top, area.Height);
    }

    private void Ticks(DrawingContext dc, double x, double top, double height)
    {
        var steps = height > 110 ? 4 : 2;
        for (var i = 0; i <= steps; i++)
            Label(dc, Format(Maximum - (Maximum - Minimum) * i / steps), new Point(x, Math.Clamp(top + height * i / steps - 7, 0, Math.Max(0, ActualHeight - 15))), TextAlignment.Left);
    }

    private IEnumerable<double> Limits() => new[] { Low, High }.OfType<double>();

    private string Format(double value) => value.ToString(Math.Abs(Maximum - Minimum) >= 10 ? "#,0" : "0.##", CultureInfo.CurrentCulture);

    private void Label(DrawingContext dc, string text, Point at, TextAlignment alignment)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, TextBrush ?? Brushes.Gray, VisualTreeHelper.GetDpi(this).PixelsPerDip) { TextAlignment = alignment };
        dc.DrawText(formatted, at);
    }
}
