using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LogDetective.Application.Fields;

/// <summary>One step of a path: a member name or an array index.</summary>
public readonly record struct FieldPathSegment(string? Name, int Index)
{
    public bool IsIndex => Name is null;
}

/// <summary>
/// A path into nested data: <c>order.items[0].sku</c>, or the same thing as a JSON path, <c>$.order.items[0]['sku']</c>.
/// Wildcards and filters are not supported; they are rejected instead of being ignored.
/// </summary>
public sealed class FieldPath
{
    public FieldPath(IReadOnlyList<FieldPathSegment> segments) => Segments = segments;

    public IReadOnlyList<FieldPathSegment> Segments { get; }

    public bool IsSimple => Segments.Count == 1 && !Segments[0].IsIndex;

    /// <exception cref="FormatException">The path is not valid.</exception>
    public static FieldPath Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var segments = new List<FieldPathSegment>();
        var source = text.Trim();
        var i = 0;
        if (source.StartsWith('$') && (source.Length == 1 || source[1] is '.' or '['))
        {
            i = 1;
        }
        else if (source.Length == 0)
        {
            throw new FormatException("The path is empty.");
        }

        while (i < source.Length)
        {
            if (source[i] == '[')
            {
                var close = FindClose(source, i);
                var content = source[(i + 1)..close].Trim();
                if (content.Length >= 2 && (content[0] is '\'' or '"') && content[^1] == content[0])
                {
                    segments.Add(new(content[1..^1], 0));
                }
                else if (int.TryParse(content, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                {
                    segments.Add(new(null, index));
                }
                else
                {
                    throw new FormatException($"'[{content}]' is not supported. Use an index such as [0] or a name such as ['name'].");
                }

                i = close + 1;
                continue;
            }

            if (source[i] == '.')
            {
                i++;
            }
            else if (i > 0 && segments.Count > 0)
            {
                throw new FormatException($"Unexpected '{source[i]}' at position {i + 1}.");
            }

            var start = i;
            while (i < source.Length && source[i] is not ('.' or '['))
            {
                i++;
            }

            var name = source[start..i];
            if (name.Length == 0)
            {
                throw new FormatException(start < source.Length && source[start] == '.'
                    ? "Recursive descent ('..') is not supported."
                    : "The path has an empty name.");
            }

            if (name == "*")
            {
                throw new FormatException("Wildcards are not supported.");
            }

            segments.Add(new(name, 0));
        }

        return new FieldPath(segments);
    }

    public static string? Validate(string? text)
    {
        try
        {
            Parse(text ?? string.Empty);
            return null;
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Walks nested dictionaries and lists. Returns null when any step is missing.</summary>
    public static object? Walk(object? value, IReadOnlyList<FieldPathSegment> segments, int from = 0)
    {
        for (var i = from; i < segments.Count && value is not null; i++)
        {
            var segment = segments[i];
            value = segment.IsIndex
                ? value is IList list && segment.Index < list.Count ? list[segment.Index] : null
                : value switch
                {
                    IReadOnlyDictionary<string, object?> map => Member(map, segment.Name!),
                    IDictionary<string, object?> map => map.TryGetValue(segment.Name!, out var v) ? v : null,
                    _ => null,
                };
        }

        return value;
    }

    public bool TryRead(JsonElement root, out JsonElement value)
    {
        value = root;
        foreach (var segment in Segments)
        {
            if (segment.IsIndex)
            {
                if (value.ValueKind != JsonValueKind.Array || segment.Index >= value.GetArrayLength())
                {
                    return false;
                }

                value = value[segment.Index];
            }
            else if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(segment.Name!, out value))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A member by exact name, else by a name that differs only in case or underscores.</summary>
    public static object? Member(IReadOnlyDictionary<string, object?> map, string name)
    {
        if (map.TryGetValue(name, out var value))
        {
            return value;
        }

        foreach (var pair in map)
        {
            if (FieldNames.AreEqual(pair.Key, name))
            {
                return pair.Value;
            }
        }

        return null;
    }

    public override string ToString()
    {
        var builder = new StringBuilder();
        foreach (var segment in Segments)
        {
            if (segment.IsIndex)
            {
                builder.Append('[').Append(segment.Index.ToString(CultureInfo.InvariantCulture)).Append(']');
            }
            else
            {
                builder.Append(builder.Length > 0 ? "." : string.Empty).Append(segment.Name);
            }
        }

        return builder.ToString();
    }

    private static int FindClose(string text, int open)
    {
        var quote = '\0';
        for (var i = open + 1; i < text.Length; i++)
        {
            if (quote != '\0')
            {
                quote = text[i] == quote ? '\0' : quote;
            }
            else if (text[i] is '\'' or '"')
            {
                quote = text[i];
            }
            else if (text[i] == ']')
            {
                return i;
            }
        }

        throw new FormatException("A '[' is not closed.");
    }
}
