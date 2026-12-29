namespace LogDetective.Domain.Logs;

/// <summary>
/// Normalized log record, modelled on the OpenTelemetry Logs Data Model.
/// Every connector converts its native records into this representation.
/// </summary>
/// <remarks>
/// <see cref="RecordId"/> is stable within its source/session only and must not be treated as globally unique.
/// <see cref="Timestamp"/> keeps the original offset when the source provided one; comparisons are UTC-based.
/// A record without a timestamp keeps <see cref="Timestamp"/> = null: timestamps are never invented.
/// </remarks>
public sealed record LogEntry
{
    public required string RecordId { get; init; }

    /// <summary>Event time as reported by the source. Null when the source did not contain one.</summary>
    public DateTimeOffset? Timestamp { get; init; }

    /// <summary>Time at which Log Detective (or the collector) observed the record.</summary>
    public DateTimeOffset? ObservedTimestamp { get; init; }

    /// <summary>OpenTelemetry severity number (1-24). Null when unknown.</summary>
    public int? SeverityNumber { get; init; }

    /// <summary>Original severity text, preserved exactly as the source provided it.</summary>
    public string? SeverityText { get; init; }

    public required string Body { get; init; }

    public string? TraceId { get; init; }

    public string? SpanId { get; init; }

    public string? CorrelationId { get; init; }

    public string? ExceptionType { get; init; }

    public string? ExceptionMessage { get; init; }

    public string? StackTrace { get; init; }

    public string? ServiceName { get; init; }

    public string? Environment { get; init; }

    public string? HostName { get; init; }

    public required string SourceId { get; init; }

    public IReadOnlyDictionary<string, object?> Resource { get; init; } = EmptyFields;

    public IReadOnlyDictionary<string, object?> Attributes { get; init; } = EmptyFields;

    /// <summary>The original record text, always available for inspection.</summary>
    public string? RawRecord { get; init; }

    /// <summary>Identifier of the record in its source system (row id, document id, line number...).</summary>
    public string? OriginalRecordId { get; init; }

    /// <summary>Set when the record could not be fully parsed. The raw record is still preserved.</summary>
    public string? ParseDiagnostic { get; init; }

    public ParseProblem ParseProblem { get; init; }

    public LogSeverity Severity => SeverityMapper.FromNumber(SeverityNumber);

    public bool IsMalformed => ParseDiagnostic is not null;

    public bool HasException => ExceptionType is not null || StackTrace is not null;

    public static readonly IReadOnlyDictionary<string, object?> EmptyFields =
        new Dictionary<string, object?>(0);
}
