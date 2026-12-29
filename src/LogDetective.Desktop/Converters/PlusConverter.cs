using System.Globalization;
using System.Windows.Data;

namespace LogDetective.Desktop.Converters;

/// <summary>Adds the parameter to a size, for example the frame around an element to its height. The result is never negative.</summary>
public sealed class PlusConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Math.Max(0, (value is double size ? size : 0) + System.Convert.ToDouble(parameter, CultureInfo.InvariantCulture));

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
