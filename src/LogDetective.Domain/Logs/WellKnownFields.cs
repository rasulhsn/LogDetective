namespace LogDetective.Domain.Logs;

/// <summary>Names of the normalized fields that the unified query model can address.</summary>
public static class WellKnownFields
{
    public const string Timestamp = "Timestamp";
    public const string Severity = "Severity";
    public const string SeverityText = "SeverityText";
    public const string Body = "Body";
    public const string TraceId = "TraceId";
    public const string SpanId = "SpanId";
    public const string CorrelationId = "CorrelationId";
    public const string ExceptionType = "ExceptionType";
    public const string ExceptionMessage = "ExceptionMessage";
    public const string ServiceName = "ServiceName";
    public const string Environment = "Environment";
    public const string HostName = "HostName";
    public const string SourceId = "SourceId";

    public static readonly IReadOnlyList<string> All =
    [
        Timestamp, Severity, SeverityText, Body, TraceId, SpanId, CorrelationId,
        ExceptionType, ExceptionMessage, ServiceName, Environment, HostName, SourceId,
    ];

    /// <summary>
    /// Reads a field from an entry: a well-known field name first, otherwise an attribute or resource key.
    /// </summary>
    public static object? GetValue(LogEntry entry, string field)
    {
        switch (field)
        {
            case Timestamp: return entry.Timestamp;
            case Severity: return entry.Severity;
            case SeverityText: return entry.SeverityText;
            case Body: return entry.Body;
            case TraceId: return entry.TraceId;
            case SpanId: return entry.SpanId;
            case CorrelationId: return entry.CorrelationId;
            case ExceptionType: return entry.ExceptionType;
            case ExceptionMessage: return entry.ExceptionMessage;
            case ServiceName: return entry.ServiceName;
            case Environment: return entry.Environment;
            case HostName: return entry.HostName;
            case SourceId: return entry.SourceId;
        }

        if (entry.Attributes.TryGetValue(field, out var value))
        {
            return value;
        }

        return entry.Resource.TryGetValue(field, out value) ? value : null;
    }
}
