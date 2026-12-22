using System.Windows.Media;
using CodeControl.Insight.Desktop.Controls;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace CodeControl.Insight.Desktop.Theme;

/// <summary>Cores e textos dos gráficos, alinhados ao tema do aplicativo.</summary>
public static class ChartTheme
{
    /// <summary>Paleta das séries: matizes distintas entre si e legíveis nos dois temas.</summary>
    public static readonly IReadOnlyList<string> SeriesColors = ["#0F9488", "#D97706", "#4F6FD8", "#B4487F", "#6B8E23", "#8A5CC2", "#C2562E", "#3B8EA5"];

    public static void Configure() => LiveCharts.Configure(config =>
    {
        config.AddSkiaSharp().AddDefaultMappers().AddLightTheme();
        if (SKTypeface.FromFamilyName("Segoe UI") is { } typeface) config.HasTextSettings(new TextSettings { DefaultTypeface = typeface });
    });

    public static SolidColorPaint Text { get; private set; } = new(SKColor.Parse("#64748B"));
    public static SolidColorPaint Grid { get; private set; } = new(SKColor.Parse("#DDE5E8"));
    public static SolidColorPaint Tooltip { get; private set; } = new(SKColors.White);
    public static SolidColorPaint TooltipText { get; private set; } = new(SKColor.Parse("#24343B"));

    private static bool _dark;

    /// <summary>O verde-petróleo padrão some no fundo escuro; nesse tema usa-se o verde mais claro da marca.</summary>
    public static string Readable(string hex) => _dark && hex.Equals("#0F766E", StringComparison.OrdinalIgnoreCase) ? "#14B8A6" : hex;

    public static void Refresh(bool dark)
    {
        _dark = dark;
        Text = new(Resource("TextMuted"));
        Grid = new(Resource("Border")) { StrokeThickness = 1 };
        Tooltip = new(Resource("Surface"));
        TooltipText = new(Resource("Text"));
    }

    public static SKColor Color(string hex, byte alpha = 255) => SKColor.TryParse(hex, out var color) ? color.WithAlpha(alpha) : SKColors.Gray;

    public static SKColor Resource(string key)
    {
        var color = (WpfApplication.Current.TryFindResource(key) as SolidColorBrush ?? Hex.Brush(null)).Color;
        return new SKColor(color.R, color.G, color.B, color.A);
    }
}
