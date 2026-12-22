using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;

namespace CodeControl.Insight.Desktop.Controls;

/// <summary>Base que permite usar o conversor direto no XAML: <c>{c:Show}</c>.</summary>
public abstract class ConverterExtension : MarkupExtension, IValueConverter
{
    public override object ProvideValue(IServiceProvider serviceProvider) => this;
    public abstract object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture);
    public virtual object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Visível quando o valor existe, é verdadeiro ou diferente de zero. Com parâmetro, quando é igual a ele.</summary>
public class ShowExtension : ConverterExtension
{
    public bool Not { get; set; }

    public override object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var on = parameter is string text
            ? text.Split('|').Contains(value?.ToString())
            : value switch { null => false, bool b => b, int i => i != 0, string s => s.Length > 0, _ => true };
        return on != Not ? Visibility.Visible : Visibility.Collapsed;
    }
}

/// <summary>Liga um RadioButton a um valor de enumeração.</summary>
public sealed class IsExtension : ConverterExtension
{
    public override object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value?.ToString() == parameter as string;

    public override object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true ? Binding.DoNothing : targetType.IsEnum ? Enum.Parse(targetType, (string)parameter!) : System.Convert.ChangeType(parameter, targetType, CultureInfo.InvariantCulture);
}

public sealed class NotExtension : ConverterExtension
{
    public override object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
    public override object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>Converte "#RRGGBB" em pincel.</summary>
public sealed class HexBrushExtension : ConverterExtension
{
    public override object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Hex.Brush(value as string);
}

public static class Hex
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = [];

    public static SolidColorBrush Brush(string? hex)
    {
        hex ??= "#64748B";
        if (Cache.TryGetValue(hex, out var brush)) return brush;
        try
        {
            brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }
        catch (FormatException)
        {
            brush = new SolidColorBrush(Colors.Gray);
        }
        brush.Freeze();
        return Cache[hex] = brush;
    }
}

/// <summary>Busca um ícone pelo nome, para ViewModels que não conhecem recursos.</summary>
public sealed class IconNameExtension : ConverterExtension
{
    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 } name ? System.Windows.Application.Current.TryFindResource("Icon." + name) : null;
}

/// <summary>Visível somente quando todas as condições são verdadeiras.</summary>
public sealed class AllShowExtension : MarkupExtension, IMultiValueConverter
{
    public override object ProvideValue(IServiceProvider serviceProvider) => this;
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) => values.All(v => v is true) ? Visibility.Visible : Visibility.Collapsed;
    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
