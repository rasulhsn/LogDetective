namespace LogDetective.Application.Common;

/// <summary>
/// Common source field names mapped to normalized fields. Used when normalizing structured records and when
/// suggesting mappings. Order matters: the first alias present in a record wins.
/// </summary>
public static class FieldAliases
{
    public static readonly IReadOnlyList<string> Timestamp =
        ["@t", "@timestamp", "timestamp", "Timestamp", "time", "Time", "ts", "datetime", "date", "eventTime",
         "event_time", "logged_at", "LoggedAt", "CreatedAt", "created_at", "TimeGenerated", "asctime"];

    public static readonly IReadOnlyList<string> Severity =
        ["@l", "level", "Level", "severity", "Severity", "SeverityText", "severity_text", "lvl", "loglevel",
         "log_level", "LogLevel", "log.level", "levelname", "priority"];

    public static readonly IReadOnlyList<string> Message =
        ["@m", "message", "Message", "msg", "RenderedMessage", "body", "Body", "text", "log", "@mt",
         "MessageTemplate"];

    public static readonly IReadOnlyList<string> Exception =
        ["@x", "exception", "Exception", "exception.stacktrace", "exception.stack_trace", "error.stack_trace", "error.stack", "stack_trace", "stackTrace", "StackTrace",
         "stacktrace", "exc_info", "error", "err", "ExceptionDetails", "exception_details"];

    public static readonly IReadOnlyList<string> ExceptionType =
        ["exception.type", "error.type", "exception_type", "ExceptionType", "error.kind", "exc_type"];

    public static readonly IReadOnlyList<string> ExceptionMessage =
        ["exception.message", "error.message", "exception_message", "ExceptionMessage"];

    public static readonly IReadOnlyList<string> TraceId =
        ["@tr", "trace_id", "traceId", "TraceId", "traceid", "trace.id", "dd.trace_id", "otelTraceID"];

    public static readonly IReadOnlyList<string> SpanId =
        ["@sp", "span_id", "spanId", "SpanId", "spanid", "span.id", "dd.span_id", "otelSpanID"];

    public static readonly IReadOnlyList<string> ParentSpanId =
        ["parent_span_id", "parentSpanId", "ParentSpanId", "parent.id", "@ps", "ParentId", "parent_id"];

    public static readonly IReadOnlyList<string> CorrelationId =
        ["CorrelationId", "correlation_id", "correlationId", "correlation.id", "X-Correlation-ID",
         "x-correlation-id", "RequestId", "request_id", "requestId", "TraceIdentifier", "ConversationId"];

    public static readonly IReadOnlyList<string> ServiceName =
        ["service", "service.name", "ServiceName", "service_name", "Application", "application", "app",
         "app_name", "Service"];

    public static readonly IReadOnlyList<string> HostName =
        ["host", "hostname", "host.name", "HostName", "MachineName", "machine", "computer", "Computer"];

    public static readonly IReadOnlyList<string> Environment =
        ["env", "environment", "Environment", "EnvironmentName", "deployment.environment"];

    /// <summary>Attribute keys that may carry an identifier useful for correlation.</summary>
    public static readonly IReadOnlyList<string> IdentifierFields =
        [.. TraceId, .. CorrelationId, .. SpanId, "ParentId", "parent_id", "parentSpanId"];

    private static readonly Dictionary<string, string> CanonicalByAlias = BuildCanonicalMap();

    /// <summary>Returns the normalized field name for a source field name, or null when unknown.</summary>
    public static string? Suggest(string sourceField)
    {
        if (CanonicalByAlias.TryGetValue(sourceField, out var canonical))
        {
            return canonical;
        }

        var compact = sourceField.Replace("_", string.Empty).Replace(".", string.Empty).Replace("-", string.Empty);
        return CanonicalByAlias.GetValueOrDefault(compact);
    }

    private static Dictionary<string, string> BuildCanonicalMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(IEnumerable<string> aliases, string canonical)
        {
            foreach (var alias in aliases)
            {
                map.TryAdd(alias, canonical);
                map.TryAdd(alias.Replace("_", string.Empty).Replace(".", string.Empty).Replace("-", string.Empty), canonical);
            }
        }

        Add(Timestamp, "Timestamp");
        Add(Severity, "SeverityText");
        Add(Message, "Body");
        Add(Exception, "Exception");
        Add(ExceptionType, "ExceptionType");
        Add(ExceptionMessage, "ExceptionMessage");
        Add(TraceId, "TraceId");
        Add(SpanId, "SpanId");
        Add(CorrelationId, "CorrelationId");
        Add(ServiceName, "ServiceName");
        Add(HostName, "HostName");
        Add(Environment, "Environment");
        return map;
    }
}
