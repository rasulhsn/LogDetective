using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace LogDetective.Desktop.Converters;

/// <summary>Connects a number with the width of a grid column, so that a view model can remember where a border was dragged to.</summary>
public sealed class PixelsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => new GridLength(value is double and > 0 ? (double)value : 1);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is GridLength { IsAbsolute: true } width ? width.Value : DependencyProperty.UnsetValue;
}
