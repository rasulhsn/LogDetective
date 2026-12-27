using System.Globalization;
using System.Windows.Data;

namespace LogDetective.Desktop.Converters;

/// <summary>Writes a number with its noun: "1 error", "2 errors". The noun is the parameter; text before a "|" goes first.</summary>
public sealed class CountedConverter : IValueConverter
{
    public static string Of(long number, string noun) => $"{number.ToString("N0", CultureInfo.CurrentCulture)} {noun}{(number == 1 ? string.Empty : "s")}";

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var parts = ((string)parameter!).Split('|');
        return (parts.Length > 1 ? parts[0] : string.Empty) + Of(System.Convert.ToInt64(value, CultureInfo.InvariantCulture), parts[^1]);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
