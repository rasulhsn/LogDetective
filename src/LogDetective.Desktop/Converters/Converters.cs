using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace LogDetective.Desktop.Converters;

/// <summary>Displays UTC-normalized timestamps in the user's local time zone (FR-060).</summary>
public sealed class LocalTimeConverter : IValueConverter
{
    public string Format { get; set; } = "yyyy-MM-dd HH:mm:ss.fff";

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        DateTimeOffset dto => dto.ToLocalTime().ToString(parameter is string p && p != "dash" ? p : Format, culture),
        null => parameter as string == "dash" ? "—" : string.Empty,
        _ => value.ToString(),
    };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is true;
        return flag ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility v && (v == Visibility.Visible) ^ Invert;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasValue = value is not null && (value is not string s || s.Length > 0);
        return hasValue ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>Collapses multi-line text to its first line for grid cells.</summary>
public sealed class FirstLineConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string text)
        {
            return value;
        }

        var index = text.IndexOfAny(['\r', '\n']);
        var line = index < 0 ? text : text[..index] + " …";
        return line.Length > 2000 ? line[..2000] + "…" : line;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Scales a count to a bar width for small inline trend charts.</summary>
public sealed class CountToWidthConverter : IMultiValueConverter
{
    public double MaxWidth { get; set; } = 120;

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not long count || values[1] is not long max || max <= 0)
        {
            return 0d;
        }

        return Math.Max(1, MaxWidth * count / max);
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Visible while a list is empty; used to say what would appear in it.</summary>
public sealed class ZeroToVisibilityConverter : IValueConverter
{
    /// <summary>Visible for everything except zero.</summary>
    public bool Invert { get; init; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is 0 != Invert ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>One of two texts for a yes or no. Parameter: "text for true|text for false".</summary>
public sealed class ChooseTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        parameter is string text && text.Split('|') is [var yes, var no] ? (value is true ? yes : no) : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Visible while a list is empty and nothing is being loaded into it. Values: number of items, is running.</summary>
public sealed class EmptyAndIdleConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [0, false] ? Visibility.Visible : Visibility.Collapsed;

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
