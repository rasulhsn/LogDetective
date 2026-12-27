using System.Collections;
using System.Globalization;
using System.Text.Json;
using LogDetective.Application.Fields;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Ldql.Semantics;

/// <summary>
/// Value rules of the language. Runtime values are string, long, double, bool, <see cref="DateTimeOffset"/>,
/// <see cref="TimeSpan"/>, <see cref="LogSeverity"/>, or nested lists and dictionaries.
/// </summary>
public static class Values
{
    public static object? Normalize(object? value) => value switch
    {
        null or string or long or double or bool or DateTimeOffset or TimeSpan => value,
        LogSeverity severity => severity == LogSeverity.Unknown ? null : severity,
        int or short or byte or sbyte or ushort or uint => System.Convert.ToInt64(value, CultureInfo.InvariantCulture),
        float or decimal or ulong => System.Convert.ToDouble(value, CultureInfo.InvariantCulture),
        DateTime time => new DateTimeOffset(time.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : time),
        Guid guid => guid.ToString(),
        _ => value,
    };

    public static FieldType TypeOf(object? value) => value switch
    {
        string => FieldType.Text,
        long or double => FieldType.Number,
        bool => FieldType.Boolean,
        DateTimeOffset => FieldType.Time,
        TimeSpan => FieldType.Duration,
        LogSeverity => FieldType.Level,
        _ => FieldType.Any,
    };

    public static string Describe(FieldType type) => type switch
    {
        FieldType.Text => "text",
        FieldType.Number => "a number",
        FieldType.Boolean => "true or false",
        FieldType.Time => "a time",
        FieldType.Duration => "a duration",
        FieldType.Level => "a level",
        _ => "a value",
    };

    /// <summary>
    /// Orders two values. Text is converted when the other side has a more specific type. Returns null when the values
    /// cannot be compared.
    /// </summary>
    public static int? Compare(object left, object right)
    {
        if (left is string && right is not string)
        {
            return Convert(left, TypeOf(right)) is { } converted ? Compare(converted, right) : null;
        }

        if (right is string && left is not string)
        {
            return Convert(right, TypeOf(left)) is { } converted ? Compare(left, converted) : null;
        }

        return (left, right) switch
        {
            (string a, string b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase),
            (long a, long b) => a.CompareTo(b),
            (long or double, long or double) => ToDouble(left).CompareTo(ToDouble(right)),
            (bool a, bool b) => a.CompareTo(b),
            (DateTimeOffset a, DateTimeOffset b) => a.CompareTo(b),
            (TimeSpan a, TimeSpan b) => a.CompareTo(b),
            (LogSeverity a, LogSeverity b) => a.CompareTo(b),
            _ => null,
        };
    }

    /// <summary>Total order for sorting: missing values last, then by type, then by value.</summary>
    public static int CompareForSort(object? left, object? right, bool descending)
    {
        if (left is null || right is null)
        {
            return left is null ? right is null ? 0 : 1 : -1;
        }

        var result = Compare(left, right) ?? TypeOf(left).CompareTo(TypeOf(right));
        return descending ? -result : result;
    }

    /// <summary>Converts text to a type, or returns null when it does not represent one.</summary>
    public static object? Convert(object? value, FieldType type)
    {
        if (value is null || TypeOf(value) == type || type == FieldType.Any)
        {
            return value;
        }

        if (type == FieldType.Text)
        {
            return ToText(value);
        }

        if (value is not string text)
        {
            return null;
        }

        return type switch
        {
            FieldType.Number => ParseNumber(text),
            FieldType.Boolean => bool.TryParse(text, out var b) ? b : null,
            FieldType.Duration => DurationText.TryParse(text, out var duration) ? duration : null,
            FieldType.Time => ParseTime(text),
            FieldType.Level => SeverityMapper.FromText(text) is var level && level != LogSeverity.Unknown ? level : null,
            _ => null,
        };
    }

    /// <summary>A time without a zone is local time.</summary>
    public static DateTimeOffset? ParseTime(string text) =>
        text.Length >= 8 && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AllowWhiteSpaces, out var time) ? time : null;

    public static object? ParseNumber(string text)
    {
        if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l))
        {
            return l;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;
    }

    /// <summary>The value as long or double, or null.</summary>
    public static object? ToNumber(object? value) => Convert(value, FieldType.Number) switch
    {
        long l => l,
        double d => d,
        _ => null,
    };

    public static double ToDouble(object value) => value is long l ? l : (double)value;

    public static string? ToText(object? value) => value switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        long l => l.ToString(CultureInfo.InvariantCulture),
        double d => d.ToString("0.###############", CultureInfo.InvariantCulture),
        DateTimeOffset t => t.ToString("yyyy-MM-dd HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
        TimeSpan t => DurationText.Format(t),
        IDictionary or IList or IReadOnlyDictionary<string, object?> => JsonSerializer.Serialize(value),
        _ => value.ToString(),
    };

    /// <summary>Whole numbers are one value whether they are stored as long or double, so they fall in one group.</summary>
    public static object? GroupKey(object? value) => value switch
    {
        double d when Math.Abs(d) < long.MaxValue && Math.Floor(d) == d => (long)d,
        IDictionary or IList => ToText(value),
        _ => value,
    };
}
