using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LogDetective.Application.Settings;

namespace LogDetective.Desktop.Services;

/// <summary>Swaps the palette dictionary; every style uses DynamicResource so the change is immediate.</summary>
public sealed class ThemeService
{
    private const int UseDarkTitleBar = 20;
    private const int TitleBarColour = 35;

    private AppTheme? _applied;

    public ThemeService() =>
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((window, _) => PaintTitleBar((Window)window)));

    public AppTheme Current => _applied ?? AppTheme.Dark;

    public void Apply(AppTheme theme)
    {
        if (theme == _applied)
        {
            return;
        }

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

        _applied = theme;
        foreach (Window window in System.Windows.Application.Current.Windows)
        {
            PaintTitleBar(window);
        }
    }

    /// <summary>Gives the title bar of Windows the colours of the theme. Older versions of Windows ignore what they do not know.</summary>
    private void PaintTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0)
        {
            return;
        }

        var dark = Current == AppTheme.Dark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, UseDarkTitleBar, ref dark, sizeof(int));
        if (window.TryFindResource("PanelBackgroundBrush") is SolidColorBrush { Color: var colour })
        {
            var value = colour.R | (colour.G << 8) | (colour.B << 16);
            _ = DwmSetWindowAttribute(handle, TitleBarColour, ref value, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
