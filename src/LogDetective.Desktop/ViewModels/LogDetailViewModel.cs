using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using LogDetective.Application.Fields;
using LogDetective.Domain.Logs;

namespace LogDetective.Desktop.ViewModels;

public sealed record FieldRow(string Name, string Value, string Group);

public sealed class JsonTreeNode
{
    public required string Name { get; init; }

    public string? Value { get; init; }

    public List<JsonTreeNode> Children { get; } = [];

    public string Display => Value is null ? Name : $"{Name}: {Value}";
}

/// <summary>Read-only presentation of one record for the detail panel (FR-052..054).</summary>
public sealed class LogDetailViewModel
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <param name="clock">Adds the corrected time next to the original one when corrections are in use.</param>
    public LogDetailViewModel(LogEntry entry, string sourceName, RecordClock? clock = null)
    {
        Entry = entry;
        Fields = BuildFields(entry, sourceName, clock);
        Raw = entry.RawRecord ?? entry.Body;
        JsonTree = TryBuildJsonTree(entry.RawRecord, out var pretty);
        PrettyJson = pretty;
        ExceptionText = BuildExceptionText(entry);
    }

    public LogEntry Entry { get; }

    public IReadOnlyList<FieldRow> Fields { get; }

    public string Raw { get; }

    public IReadOnlyList<JsonTreeNode> JsonTree { get; }

    public string? PrettyJson { get; }

    public bool HasJson => JsonTree.Count > 0;

    public string? ExceptionText { get; }

    public bool HasException => ExceptionText is not null;

    public string Summary =>
        $"{Entry.Timestamp?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.CurrentCulture) ?? "undated"}  ·  {Entry.SeverityText ?? Entry.Severity.ToString()}  ·  {Entry.OriginalRecordId ?? Entry.RecordId}";

    private static List<FieldRow> BuildFields(LogEntry e, string sourceName, RecordClock? clock)
    {
        var rows = new List<FieldRow>();
        void Add(string name, object? value, string group = "Normalized")
        {
            if (value is not null && (value is not string s || s.Length > 0))
            {
                rows.Add(new FieldRow(name, Format(value), group));
            }
        }

        Add("Timestamp (local)", e.Timestamp?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fffffff zzz", CultureInfo.InvariantCulture));
        Add("Timestamp (original)", e.Timestamp?.ToString("O", CultureInfo.InvariantCulture));
        Add("Timestamp", e.Timestamp is null ? "not present in the source" : null);
        if (e.Timestamp is not null && clock?.CorrectionOf(e) is { } correction && correction != TimeSpan.Zero)
        {
            Add("Timestamp (corrected)", $"{clock.TimeOf(e)!.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fffffff zzz", CultureInfo.InvariantCulture)}, clock correction {DurationText.HumanizeSigned(correction)}");
        }

        Add("Observed", e.ObservedTimestamp?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        Add("Severity", e.Severity);
        Add("Severity (original)", e.SeverityText);
        Add("Severity number", e.SeverityNumber);
        Add("Message", e.Body);
        Add("Service", e.ServiceName);
        Add("Host", e.HostName);
        Add("Environment", e.Environment);
        Add("Correlation ID", e.CorrelationId);
        Add("Trace ID", e.TraceId);
        Add("Span ID", e.SpanId);
        Add("Exception type", e.ExceptionType);
        Add("Exception message", e.ExceptionMessage);
        Add("Source", sourceName);
        Add("Record", e.OriginalRecordId ?? e.RecordId);
        Add("Parse diagnostic", e.ParseDiagnostic);

        foreach (var (key, value) in e.Attributes.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            Add(key, value, "Attributes");
        }

        foreach (var (key, value) in e.Resource.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            Add(key, value, "Source metadata");
        }

        return rows;
    }

    private static string Format(object value) => value switch
    {
        string s => s,
        IDictionary or IList => JsonSerializer.Serialize(value),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static string? BuildExceptionText(LogEntry e)
    {
        if (!e.HasException)
        {
            return null;
        }

        var builder = new StringBuilder();
        if (e.ExceptionType is not null)
        {
            builder.Append(e.ExceptionType);
            if (e.ExceptionMessage is not null)
            {
                builder.Append(": ").Append(e.ExceptionMessage);
            }

            builder.AppendLine();
        }

        if (e.StackTrace is not null)
        {
            builder.Append(e.StackTrace);
        }

        return builder.ToString();
    }

    private static IReadOnlyList<JsonTreeNode> TryBuildJsonTree(string? raw, out string? pretty)
    {
        pretty = null;
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 2_000_000)
        {
            return [];
        }

        var trimmed = raw.TrimStart();
        if (!trimmed.StartsWith('{') && !trimmed.StartsWith('['))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            pretty = JsonSerializer.Serialize(document.RootElement, Indented);
            var root = new JsonTreeNode { Name = document.RootElement.ValueKind == JsonValueKind.Array ? "[ ]" : "{ }" };
            AddChildren(root, document.RootElement, 0);
            return root.Children;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void AddChildren(JsonTreeNode parent, JsonElement element, int depth)
    {
        if (depth > 32)
        {
            return;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                parent.Children.Add(CreateNode(property.Name, property.Value, depth));
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray())
            {
                parent.Children.Add(CreateNode($"[{index++}]", item, depth));
            }
        }
    }

    private static JsonTreeNode CreateNode(string name, JsonElement value, int depth)
    {
        var node = new JsonTreeNode
        {
            Name = name,
            Value = value.ValueKind switch
            {
                JsonValueKind.Object => null,
                JsonValueKind.Array => $"[{value.GetArrayLength()}]",
                JsonValueKind.String => value.GetString(),
                _ => value.GetRawText(),
            },
        };
        AddChildren(node, value, depth + 1);
        return node;
    }
}
