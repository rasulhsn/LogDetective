using System.Globalization;
using System.Windows.Data;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Semantics;

namespace LogDetective.Desktop.Converters;

/// <summary>Shows a query value for reading: local time, short durations, first line of long text.</summary>
public sealed class LdqlValueConverter : IValueConverter
{
    public static string Format(object? value, CultureInfo culture) => value switch
    {
        null => string.Empty,
        DateTimeOffset t => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", culture),
        TimeSpan t => DurationText.Humanize(t),
        long l => l.ToString("N0", culture),
        double d => d.ToString("#,0.###", culture),
        _ => Values.ToText(value) ?? string.Empty,
    };

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var text = Format(value, culture);
        var end = text.AsSpan().IndexOfAny('\r', '\n');
        text = end < 0 ? text : text[..end] + " …";
        return text.Length > 2000 ? text[..2000] + "…" : text;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
