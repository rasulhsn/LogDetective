using LogDetective.Application.Common;
using LogDetective.Application.Fields;

namespace LogDetective.Application.Quality.Records;

/// <summary>What a field means for the investigation of a log. Several source names can have the same role.</summary>
public enum FieldRole
{
    None = 0,
    Timestamp,
    Level,
    Message,
    Template,
    Logger,
    Service,
    Environment,
    Version,
    Host,
    Container,
    Operation,
    EventId,
    Endpoint,
    HttpMethod,
    HttpStatus,
    Duration,
    TraceId,
    SpanId,
    ParentSpanId,
    CorrelationId,
    RequestId,
    MessageId,
    CausationId,
    Messaging,
    Payload,
    Exception,
    IngestionTime,
}

/// <summary>The names under which common libraries and the semantic conventions of OpenTelemetry write each role.</summary>
public static class FieldRoles
{
    private static readonly (FieldRole Role, string Name, IReadOnlyList<string> Aliases)[] Known =
    [
        (FieldRole.Timestamp, "timestamp", FieldAliases.Timestamp),
        (FieldRole.Level, "level", FieldAliases.Severity),
        (FieldRole.Message, "message", ["@m", "message", "msg", "RenderedMessage", "body", "text", "log"]),
        (FieldRole.Template, "template", ["@mt", "MessageTemplate", "{OriginalFormat}", "message_template", "message.template", "messageFormat"]),
        (FieldRole.Logger, "logger", ["logger", "logger_name", "SourceContext", "Category", "log.logger", "otel.scope.name", "name"]),
        (FieldRole.Service, "service", FieldAliases.ServiceName),
        (FieldRole.Environment, "environment", [.. FieldAliases.Environment, "deployment.environment.name"]),
        (FieldRole.Version, "version", ["service.version", "version", "app_version", "application_version", "assembly_version", "app.version", "release", "build"]),
        (FieldRole.Host, "host", FieldAliases.HostName),
        (FieldRole.Container, "container", ["container.id", "container.name", "container_id", "container_name", "container", "k8s.pod.name", "kubernetes.pod.name", "pod", "pod_name", "k8s.pod.uid"]),
        (FieldRole.Operation, "operation", ["operation", "operation_name", "operation.name", "RequestName", "ActionName", "span.name", "messaging.operation", "messaging.operation.name", "job", "job_name", "command", "use_case", "handler", "rpc.method", "method_name"]),
        (FieldRole.EventId, "event_id", ["event_id", "EventId", "event.id", "@i", "event.code", "EventId.Id", "event.name", "eventName"]),
        (FieldRole.Endpoint, "endpoint", ["http.route", "url.path", "http.target", "request_path", "path", "uri", "url", "cs-uri-stem", "http.url", "url.full", "endpoint", "route", "request_uri"]),
        (FieldRole.HttpMethod, "http_method", ["http.method", "http.request.method", "method", "request_method", "cs-method", "http_method", "verb"]),
        (FieldRole.HttpStatus, "http_status", ["http.status_code", "http.response.status_code", "status_code", "status", "sc-status", "http_status", "response_status", "response_code"]),
        (FieldRole.Duration, "duration", ["duration", "duration_ms", "elapsed", "elapsed_ms", "elapsed_milliseconds", "duration_milliseconds", "latency", "latency_ms", "response_time", "response_time_ms", "took", "took_ms", "time-taken", "duration_ns", "duration_us", "duration_s", "duration_seconds", "elapsed_seconds", "event.duration", "processing_time", "execution_time", "http.server.request.duration"]),
        (FieldRole.TraceId, "trace_id", FieldAliases.TraceId),
        (FieldRole.SpanId, "span_id", FieldAliases.SpanId),
        (FieldRole.ParentSpanId, "parent_span_id", FieldAliases.ParentSpanId),
        (FieldRole.CorrelationId, "correlation_id", ["correlation_id", "correlation.id", "x-correlation-id", "ConversationId"]),
        (FieldRole.RequestId, "request_id", ["request_id", "request.id", "http.request.id", "x-request-id", "TraceIdentifier"]),
        (FieldRole.MessageId, "message_id", ["message_id", "messaging.message.id", "messaging.message_id"]),
        (FieldRole.CausationId, "causation_id", ["causation_id", "causation.id", "x-causation-id"]),
        (FieldRole.Messaging, "messaging", ["messaging.system", "messaging.destination.name", "messaging.destination", "topic", "queue", "queue_name", "exchange", "routing_key", "partition", "kafka.topic", "consumer_group", "topic_name", "delivery_tag"]),
        (FieldRole.Payload, "payload", ["request_body", "response_body", "http.request.body.content", "http.response.body.content", "payload", "request_payload", "response_payload", "raw_body"]),
        (FieldRole.Exception, "exception", [.. FieldAliases.Exception, .. FieldAliases.ExceptionType, .. FieldAliases.ExceptionMessage]),
        (FieldRole.IngestionTime, "ingestion_time", ["event.ingested", "ingested_at", "ingest_time", "ingestion_time", "received_at", "observed_timestamp", "observed_time_unix_nano"]),
    ];

    private static readonly Dictionary<string, FieldRole> RoleByName = Known.ToDictionary(k => k.Name, k => k.Role, FieldNameComparer.Instance);

    /// <summary>The name used in profiles and in texts.</summary>
    public static string NameOf(FieldRole role) => Known.First(k => k.Role == role).Name;

    public static FieldRole? Find(string name) => RoleByName.TryGetValue(name, out var role) ? role : null;

    public static IReadOnlyList<string> Names { get; } = Known.Select(k => k.Name).ToList();

    /// <summary>Role and rank by source name. The lower rank wins when a record has several fields of one role.</summary>
    internal static Dictionary<string, (FieldRole Role, int Rank)> Index(IReadOnlyDictionary<string, IReadOnlyList<string>> aliases)
    {
        var index = new Dictionary<string, (FieldRole, int)>(FieldNameComparer.Instance);
        foreach (var (name, own) in aliases.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            if (Find(name) is { } role)
            {
                for (var i = 0; i < own.Count; i++)
                {
                    index[own[i]] = (role, i - own.Count);
                }
            }
        }

        foreach (var (role, name, names) in Known)
        {
            for (var i = 0; i < names.Count; i++)
            {
                index.TryAdd(names[i], (role, i));
            }

            index.TryAdd(name, (role, names.Count));
        }

        return index;
    }
}
