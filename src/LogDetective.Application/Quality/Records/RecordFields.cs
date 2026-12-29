using System.Buffers;
using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using LogDetective.Application.Quality.Statistics;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Quality.Records;

public enum FieldKind
{
    Null = 0,
    Text,
    Number,
    Boolean,
    Object,
    List,
}

/// <param name="Hash">Of the value; of the names of the members for an object.</param>
public readonly record struct FieldValue(FieldNode Node, FieldKind Kind, bool IsEmpty, ulong Hash);

public enum RecordShape
{
    /// <summary>Text only.</summary>
    Text = 0,

    /// <summary>Text with some <c>name=value</c> pairs.</summary>
    TextWithValues,

    /// <summary>JSON, or columns of a table.</summary>
    Structured,
}

/// <summary>The fields of one record as the source wrote them, including empty ones.</summary>
internal sealed class RecordFields
{
    private static readonly int RoleCount = Enum.GetValues<FieldRole>().Length;

    public List<FieldValue> Values { get; } = new(16);

    public string?[] Roles { get; } = new string?[RoleCount];

    private readonly sbyte[] _ranks = new sbyte[RoleCount];

    public RecordShape Shape { get; set; }

    public bool IsJson { get; set; }

    /// <summary>Bits of the expected fields that have a value.</summary>
    public ulong Expected { get; set; }

    /// <summary>A name that occurs twice in one object. Readers keep only one of the values.</summary>
    public FieldNode? Duplicate { get; set; }

    /// <summary>Fields that were not kept because there are too many different names.</summary>
    public int Dropped { get; set; }

    /// <summary>A text field that contains JSON.</summary>
    public FieldNode? EmbeddedJson { get; set; }

    public void SetRole(FieldNode node, string? value)
    {
        if (node.Role != FieldRole.None && !string.IsNullOrEmpty(value) && (Roles[(int)node.Role] is null || node.Rank < _ranks[(int)node.Role]))
        {
            Roles[(int)node.Role] = value;
            _ranks[(int)node.Role] = (sbyte)Math.Clamp(node.Rank, sbyte.MinValue, sbyte.MaxValue);
        }
    }

    public void Found(FieldNode node)
    {
        if (node.Expected >= 0)
        {
            Expected |= 1UL << node.Expected;
        }
    }
}

/// <summary>
/// Reads the fields of a record in one pass. The original JSON is read again instead of using the normalized record,
/// because normalizing hides what matters here: original names, empty values and duplicates.
/// </summary>
internal sealed class FieldReader(FieldTree tree)
{
    private const int MaxDepth = 6;
    private const int MaxRoleLength = 2_000;

    public RecordFields Read(LogEntry entry)
    {
        var fields = new RecordFields();
        var raw = entry.RawRecord;
        if (raw is not null && LooksLikeJson(raw) && TryReadJson(raw, fields))
        {
            fields.IsJson = true;
            fields.Shape = RecordShape.Structured;
            ReadMap(entry.Resource, fields, isResource: true);
            return fields;
        }

        fields = new RecordFields();
        ReadMap(entry.Attributes, fields, isResource: false);
        if (entry.ParseProblem is ParseProblem.None or ParseProblem.UnreadTime && entry.Attributes.Count > 0)
        {
            // Values that also stand in the text as name=value were picked out of a line of text.
            var own = raw is null ? [] : entry.Attributes.Where(a => !IsFromLayout(raw, a.Key, a.Value as string)).Select(a => a.Key).ToList();
            fields.Shape = raw is null ? RecordShape.Structured : own.Count == 0 ? RecordShape.Text
                : own.TrueForAll(k => raw.Contains(k + "=", StringComparison.OrdinalIgnoreCase)) ? RecordShape.TextWithValues : RecordShape.Structured;
        }

        ReadMap(entry.Resource, fields, isResource: true);
        return fields;
    }

    /// <summary>
    /// The text parser takes thread, logger and event ID from the usual layouts "[main] INFO c.e.Orders - ..." and
    /// "info: Shop.Orders[17]". A line with these is still plain text.
    /// </summary>
    private static bool IsFromLayout(string raw, string name, string? value)
    {
        if (value is not { Length: > 0 } || name is not ("thread" or "logger" or "event_id") || raw.IndexOf(value, StringComparison.Ordinal) is not (>= 0 and var start))
        {
            return false;
        }

        var after = raw.AsSpan(start + value.Length).TrimStart(' ');
        return after.Length > 0 && (name == "logger" ? after[0] is '[' or '-' or ':' : after[0] == ']');
    }

    /// <summary>The text of one field, for an example. Null when the record does not have it.</summary>
    public static string? ReadValue(LogEntry entry, FieldNode node)
    {
        var names = new Stack<string>();
        for (var n = node; n.Id != 0; n = n.Parent!)
        {
            names.Push(n.Name);
        }

        if (entry.RawRecord is { } raw && LooksLikeJson(raw))
        {
            try
            {
                using var document = JsonDocument.Parse(raw, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                var element = document.RootElement;
                if (names.All(n => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(n, out element)))
                {
                    return element.ValueKind == JsonValueKind.String ? element.GetString() : element.GetRawText();
                }
            }
            catch (JsonException)
            {
                // Not JSON after all; the normalized fields are used.
            }
        }

        foreach (var map in new[] { entry.Attributes, entry.Resource })
        {
            object? value = map;
            if (names.All(n => value is IReadOnlyDictionary<string, object?> m && m.TryGetValue(n, out value)))
            {
                return TextOf(value);
            }
        }

        return null;
    }

    private static bool LooksLikeJson(string raw)
    {
        var start = raw.AsSpan().IndexOfAnyExcept(" \t\r\n\uFEFF");
        return start >= 0 && raw[start] == '{';
    }

    private bool TryReadJson(string raw, RecordFields fields)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(raw.Length));
        var names = ArrayPool<char>.Shared.Rent(256);
        try
        {
            var length = Encoding.UTF8.GetBytes(raw.AsSpan().TrimStart('\uFEFF'), buffer);
            var reader = new Utf8JsonReader(buffer.AsSpan(0, length), new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            reader.Read();
            ReadObject(ref reader, tree.Root, fields, ref names);

            // One message of the OpenTelemetry protocol: its fields are lists of names and values that the parser has already resolved.
            return !fields.Values.Exists(v => v.Node.Name is "timeUnixNano" or "startTimeUnixNano" && v.Node.Depth == 1);
        }
        catch (JsonException)
        {
            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            ArrayPool<char>.Shared.Return(names);
        }
    }

    /// <returns>A hash of the names of the members, whatever their order is.</returns>
    private ulong ReadObject(ref Utf8JsonReader reader, FieldNode parent, RecordFields fields, ref char[] names)
    {
        ulong shape = 0;
        var first = fields.Values.Count;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var size = reader.HasValueSequence ? 0 : reader.ValueSpan.Length;
            if (size > names.Length)
            {
                ArrayPool<char>.Shared.Return(names);
                names = ArrayPool<char>.Shared.Rent(size);
            }

            var written = reader.CopyString(names);
            var node = tree.Child(parent, names.AsSpan(0, written));
            reader.Read();
            if (node is null)
            {
                fields.Dropped++;
                reader.Skip();
                continue;
            }

            shape += StableHash.Mix((ulong)node.Id);
            for (var i = first; i < fields.Values.Count && fields.Duplicate is null; i++)
            {
                fields.Duplicate = ReferenceEquals(fields.Values[i].Node, node) ? node : null;
            }

            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject when node.Depth < MaxDepth:
                    var place = fields.Values.Count;
                    fields.Values.Add(default);
                    var members = ReadObject(ref reader, node, fields, ref names);
                    fields.Values[place] = new FieldValue(node, FieldKind.Object, members == 0, members);
                    if (members != 0)
                    {
                        fields.Found(node);
                    }

                    break;
                case JsonTokenType.StartObject or JsonTokenType.StartArray:
                    var kind = reader.TokenType == JsonTokenType.StartArray ? FieldKind.List : FieldKind.Object;
                    var start = reader.TokenStartIndex;
                    reader.Skip();
                    var isEmpty = reader.TokenStartIndex - start <= 1;
                    Add(fields, node, kind, isEmpty, (ulong)(reader.TokenStartIndex - start), null);
                    break;
                case JsonTokenType.String:
                    var text = node.Role != FieldRole.None && reader.ValueSpan.Length <= MaxRoleLength ? reader.GetString() : null;
                    if (fields.EmbeddedJson is null && reader.ValueIsEscaped && IsEmbeddedJson(reader.ValueSpan))
                    {
                        fields.EmbeddedJson = node;
                    }

                    Add(fields, node, FieldKind.Text, reader.ValueSpan.Length == 0, StableHash.Of(reader.ValueSpan), text);
                    break;
                case JsonTokenType.Number:
                    Add(fields, node, FieldKind.Number, false, StableHash.Of(reader.ValueSpan), node.Role == FieldRole.None ? null : Encoding.UTF8.GetString(reader.ValueSpan));
                    break;
                case JsonTokenType.True or JsonTokenType.False:
                    Add(fields, node, FieldKind.Boolean, false, reader.TokenType == JsonTokenType.True ? 1UL : 2UL, null);
                    break;
                default:
                    Add(fields, node, FieldKind.Null, true, 0, null);
                    break;
            }
        }

        return shape;
    }

    /// <summary>An escaped JSON object of at least one member. Checked by its beginning and end only, so it stays cheap.</summary>
    private static bool IsEmbeddedJson(ReadOnlySpan<byte> value)
    {
        value = value.Trim((byte)' ');
        return value.Length > 8 && ((value[0] == '{' && value[^1] == '}') || (value[0] == '[' && value[^1] == ']')) && value.IndexOf("\\\":"u8) > 0;
    }

    private void ReadMap(IReadOnlyDictionary<string, object?> map, RecordFields fields, bool isResource)
    {
        foreach (var (name, value) in map)
        {
            // Added by the reader of a file; not written by the application.
            if (!(isResource && name.StartsWith("log.file.", StringComparison.Ordinal)))
            {
                ReadMember(tree.Root, name, value, fields);
            }
        }
    }

    private void ReadMember(FieldNode parent, string name, object? value, RecordFields fields)
    {
        if (tree.Child(parent, name) is not { } node)
        {
            fields.Dropped++;
            return;
        }

        switch (value)
        {
            case null:
                Add(fields, node, FieldKind.Null, true, 0, null);
                break;
            case IReadOnlyDictionary<string, object?> map:
                var shape = 0UL;
                var place = fields.Values.Count;
                fields.Values.Add(default);
                if (node.Depth < MaxDepth)
                {
                    foreach (var (key, member) in map)
                    {
                        shape += StableHash.Of(key);
                        ReadMember(node, key, member, fields);
                    }
                }

                fields.Values[place] = new FieldValue(node, FieldKind.Object, map.Count == 0, shape);
                if (map.Count > 0)
                {
                    fields.Found(node);
                }

                break;
            case string text:
                if (fields.EmbeddedJson is null && text.Length > 8 && text.AsSpan().Trim() is ['{', .., '}'] or ['[', .., ']'] && text.Contains("\":", StringComparison.Ordinal))
                {
                    fields.EmbeddedJson = node;
                }

                Add(fields, node, FieldKind.Text, text.Length == 0, StableHash.Of(text), text);
                break;
            case bool flag:
                Add(fields, node, FieldKind.Boolean, false, flag ? 1UL : 2UL, null);
                break;
            case IList list:
                Add(fields, node, FieldKind.List, list.Count == 0, (ulong)list.Count, null);
                break;
            default:
                var written = TextOf(value)!;
                Add(fields, node, value is DateTimeOffset or DateTime or Guid or TimeSpan ? FieldKind.Text : FieldKind.Number, false, StableHash.Of(written), written);
                break;
        }
    }

    private static string? TextOf(object? value) => value switch
    {
        null => null,
        string text => text,
        DateTimeOffset time => time.ToString("O", CultureInfo.InvariantCulture),
        IReadOnlyDictionary<string, object?> or IList => JsonSerializer.Serialize(value),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    private static void Add(RecordFields fields, FieldNode node, FieldKind kind, bool isEmpty, ulong hash, string? text)
    {
        fields.Values.Add(new FieldValue(node, kind, isEmpty, hash));
        if (!isEmpty)
        {
            fields.Found(node);
            fields.SetRole(node, text);
        }
    }
}
