using LogDetective.Application.Common;
using LogDetective.Domain.Errors;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Fields;

/// <summary>
/// Finds the value a field name refers to. A normalized field wins; when it has no value, a source field of the same
/// name is used. A source key that literally contains dots wins over a nested path.
/// </summary>
/// <param name="clock">Used by <c>corrected_timestamp</c>. Every other field, <c>timestamp</c> included, is what the source says.</param>
public sealed class FieldResolver(IReadOnlyDictionary<string, string>? sourceNames = null, RecordClock? clock = null)
{
    private static readonly ErrorFingerprinter Fingerprinter = new();
    private const string CorrectedTimestamp = "corrected_timestamp";

    private static readonly (FieldDefinition Definition, Func<LogEntry, object?> Read)[] Fields =
    [
        (new("timestamp", FieldType.Time, "Event time as written by the source"), e => e.Timestamp),
        (new(CorrectedTimestamp, FieldType.Time, "Event time with the clock corrections of the workspace"), e => e.Timestamp),
        (new("level", FieldType.Level, "Normalized level"), e => e.Severity == LogSeverity.Unknown ? null : e.Severity),
        (new("message", FieldType.Text, "Log message"), e => e.Body),
        (new("service", FieldType.Text, "Service name"), e => e.ServiceName),
        (new("source", FieldType.Text, "Name of the log source"), e => e.SourceId),
        (new("host", FieldType.Text, "Host name"), e => e.HostName),
        (new("environment", FieldType.Text, "Environment"), e => e.Environment),
        (new("correlation_id", FieldType.Text, "Correlation ID"), e => e.CorrelationId),
        (new("trace_id", FieldType.Text, "Trace ID"), e => e.TraceId),
        (new("span_id", FieldType.Text, "Span ID"), e => e.SpanId),
        (new("parent_span_id", FieldType.Text, "Parent span ID"), ParentSpanId),
        (new("duration", FieldType.Any, "Duration reported by the record, when its unit is known"), e => SpanTiming.TryRead(e)?.Duration),
        (new("exception_type", FieldType.Text, "Exception type"), e => e.ExceptionType),
        (new("exception_message", FieldType.Text, "Exception message"), e => e.ExceptionMessage),
        (new("stack_trace", FieldType.Text, "Stack trace"), e => e.StackTrace),
        (new("error_pattern", FieldType.Text, "Error with variable values removed"),
            e => ErrorFingerprinter.IsErrorCandidate(e) ? Fingerprinter.Compute(e).DisplayName : null),
        (new("template", FieldType.Text, "Message with variable values removed"), e => Fingerprinter.NormalizeText(FirstLine(e.Body))),
        (new("raw", FieldType.Text, "Original record text"), e => e.RawRecord),
        (new("is_malformed", FieldType.Boolean, "The record could not be parsed completely"), e => e.IsMalformed),
        (new("record_id", FieldType.Text, "Record ID in its source"), e => e.OriginalRecordId ?? e.RecordId),
    ];

    private static readonly Dictionary<string, int> IndexByName = Fields
        .Select((f, i) => (f.Definition.Name, i))
        .ToDictionary(p => p.Name, p => p.i, FieldNameComparer.Instance);

    // Names that people know from the normalized model or from other tools.
    private static readonly Dictionary<string, string> Synonyms = new(FieldNameComparer.Instance)
    {
        ["severity"] = "level", ["body"] = "message", ["service_name"] = "service", ["host_name"] = "host",
        ["parent_id"] = "parent_span_id", ["time"] = "timestamp",
    };

    public static IReadOnlyList<FieldDefinition> KnownFields { get; } = Fields.Select(f => f.Definition).ToList();

    public static FieldDefinition? Find(string name) =>
        IndexByName.TryGetValue(name, out var i) || (Synonyms.TryGetValue(name, out var canonical) && IndexByName.TryGetValue(canonical, out i))
            ? Fields[i].Definition
            : null;

    public Func<LogEntry, object?> Compile(string path) => Compile(FieldPath.Parse(path));

    public Func<LogEntry, object?> Compile(FieldPath path)
    {
        var fromSource = CompileSourceField(path);
        if (!path.IsSimple || Find(path.Segments[0].Name!) is not { } known)
        {
            return fromSource;
        }

        if (known.Name == "source" && sourceNames is not null)
        {
            return e => sourceNames.GetValueOrDefault(e.SourceId, e.SourceId);
        }

        if (known.Name == CorrectedTimestamp && clock is { IsCorrecting: true })
        {
            return e => clock.TimeOf(e);
        }

        var read = Fields[IndexByName[known.Name]].Read;
        // A source value cannot stand in for a typed field: it would not have the promised type.
        return known.Type is (FieldType.Text or FieldType.Any) && !IsIdentifier(known.Name) ? e => read(e) ?? fromSource(e) : read;
    }

    /// <summary>Parent span of a record, from any of the usual attribute names.</summary>
    public static string? ParentSpanId(LogEntry entry)
    {
        if (entry.Attributes.Count == 0)
        {
            return null;
        }

        foreach (var alias in FieldAliases.ParentSpanId)
        {
            if (entry.Attributes.TryGetValue(alias, out var value) && value?.ToString() is { Length: > 0 } text)
            {
                return text;
            }
        }

        return null;
    }

    private static Func<LogEntry, object?> CompileSourceField(FieldPath path)
    {
        // "a.b.c" is looked up as the key "a.b.c", then "a.b" + c, then "a" + b.c.
        var names = path.Segments.TakeWhile(s => !s.IsIndex).Select(s => s.Name!).ToList();
        var prefixes = Enumerable.Range(1, names.Count).Reverse().Select(n => (Key: string.Join('.', names.Take(n)), Length: n)).ToArray();
        var segments = path.Segments;

        object? Find(IReadOnlyDictionary<string, object?> map)
        {
            if (map.Count == 0)
            {
                return null;
            }

            foreach (var (key, length) in prefixes)
            {
                if (FieldPath.Walk(FieldPath.Member(map, key), segments, length) is { } value)
                {
                    return value;
                }
            }

            return null;
        }

        return e => Find(e.Attributes) ?? Find(e.Resource);
    }

    /// <summary>
    /// Identifier fields never fall back to a source field: sources search them by the mapped field only, so a fallback
    /// would give different answers for pushed-down and local queries.
    /// </summary>
    private static bool IsIdentifier(string name) => name is "trace_id" or "span_id" or "correlation_id";

    private static string FirstLine(string text)
    {
        var index = text.AsSpan().IndexOfAny('\r', '\n');
        return index < 0 ? text : text[..index];
    }
}
