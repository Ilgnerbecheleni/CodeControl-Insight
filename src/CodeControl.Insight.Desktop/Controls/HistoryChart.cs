using System.Windows;
using System.Windows.Controls;
using CodeControl.Insight.Desktop.Theme;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView.SKCharts;
using LiveChartsCore.SkiaSharpView.WPF;

namespace CodeControl.Insight.Desktop.Controls;

/// <summary>Gráfico do aplicativo. Concentra o uso da biblioteca de gráficos em um único lugar.</summary>
public sealed class HistoryChart : ContentControl
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(nameof(Model), typeof(ChartModel), typeof(HistoryChart), new PropertyMetadata(OnModelChanged));
    public static readonly DependencyProperty CanZoomProperty = DependencyProperty.Register(nameof(CanZoom), typeof(bool), typeof(HistoryChart), new PropertyMetadata(OnModelChanged));

    private CartesianChart? _chart;

    public HistoryChart() => (Focusable, IsTabStop) = (false, false);

    public ChartModel? Model { get => (ChartModel?)GetValue(ModelProperty); set => SetValue(ModelProperty, value); }
    public bool CanZoom { get => (bool)GetValue(CanZoomProperty); set => SetValue(CanZoomProperty, value); }

    private static void OnModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((HistoryChart)d).Apply();

    private void Apply()
    {
        if (Model is not { } model) return;
        if (_chart is null) Content = _chart = new CartesianChart { AnimationsSpeed = TimeSpan.Zero, Background = System.Windows.Media.Brushes.Transparent };
        _chart.ZoomMode = CanZoom ? ZoomAndPanMode.X : ZoomAndPanMode.None;
        _chart.LegendPosition = model.Series.Count > 1 ? LegendPosition.Bottom : LegendPosition.Hidden;
        (_chart.LegendTextPaint, _chart.LegendTextSize) = (ChartTheme.Text, 12);
        (_chart.TooltipTextPaint, _chart.TooltipBackgroundPaint, _chart.TooltipTextSize) = (ChartTheme.TooltipText, ChartTheme.Tooltip, 12);
        (_chart.XAxes, _chart.YAxes, _chart.Series) = (model.XAxes, model.YAxes, model.Series);
    }

    /// <summary>Imagem do gráfico para os relatórios em PDF, sempre em fundo branco.</summary>
    public static byte[]? ToPng(ChartModel model, int width = 1400, int height = 560)
    {
        var chart = new SKCartesianChart
        {
            Width = width, Height = height, Series = model.Series, XAxes = model.XAxes, YAxes = model.YAxes,
            LegendPosition = model.Series.Count > 1 ? LegendPosition.Bottom : LegendPosition.Hidden, LegendTextPaint = ChartTheme.Text, LegendTextSize = 18, Background = SkiaSharp.SKColors.White
        };
        using var image = chart.GetImage();
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
        return data?.ToArray();
    }
}
