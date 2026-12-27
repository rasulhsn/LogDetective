using System.Windows;
using LogDetective.Application.Settings;

namespace LogDetective.Desktop.Services;

/// <summary>Swaps the palette dictionary; every style uses DynamicResource so the change is immediate.</summary>
public sealed class ThemeService
{
    public AppTheme Current { get; private set; } = AppTheme.Dark;

    public void Apply(AppTheme theme)
    {
        var dictionaries = System.Windows.Application.Current.Resources.MergedDictionaries;
        var palette = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/LogDetective;component/Themes/{theme}.xaml", UriKind.Absolute),
        };

        // Index 0 is reserved for the palette (see App.xaml).
        if (dictionaries.Count > 0)
        {
            dictionaries[0] = palette;
        }
        else
        {
            dictionaries.Add(palette);
        }

        Current = theme;
    }
}
