using System.Windows;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Settings;

namespace CodeControl.Insight.Desktop.Theme;

/// <summary>Troca o dicionário de cores em execução. As telas usam DynamicResource e se atualizam sozinhas.</summary>
public sealed class ThemeManager(ISettingsStore settings)
{
    public event Action? Changed;
    public bool IsDark { get; private set; }

    public void Apply()
    {
        IsDark = settings.Get<AppearanceSettings>().Theme == AppTheme.Dark;
        var name = IsDark ? "Dark" : "Light";
        WpfApplication.Current.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri($"/CodeControlInsight;component/Theme/Colors.{name}.xaml", UriKind.Relative) };
        ChartTheme.Refresh(IsDark);
        Changed?.Invoke();
    }
}
