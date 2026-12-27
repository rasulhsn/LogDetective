using System.Collections.Concurrent;
using System.Globalization;
using System.Windows.Data;

namespace LogDetective.Desktop.Services;

/// <summary>Maps source ids to display names for grid cells without wrapping every record in a view model.</summary>
public sealed class SourceNameConverter : IValueConverter
{
    private static readonly ConcurrentDictionary<string, string> Names = new();

    public static void Set(string id, string name) => Names[id] = name;

    public static string NameOf(string id) => Names.TryGetValue(id, out var name) ? name : id;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string id && Names.TryGetValue(id, out var name) ? name : value;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
