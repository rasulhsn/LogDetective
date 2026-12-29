using System.Globalization;
using System.Text.Json;
using LogDetective.Domain.Logs;
using LogDetective.Infrastructure.Files.Parsing;

namespace LogDetective.Infrastructure.OpenTelemetry;

/// <summary>
/// Turns one OTLP export message (JSON form) into records: log records, spans, and the events of spans. A span becomes a
/// record at its start time whose attributes hold both times, so waterfalls and durations are exact.
/// </summary>
internal static class OtlpReader
{
    private static readonly string[] SpanKinds = ["unspecified", "internal", "server", "client", "producer", "consumer"];

    public static bool IsExport(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && (root.TryGetProperty("resourceLogs", out _) || root.TryGetProperty("resourceSpans", out _));

    /// <param name="idPrefix">Followed by the number of the record within the message.</param>
    public static IEnumerable<LogEntry> Read(JsonElement root, string sourceId, string idPrefix, IReadOnlyDictionary<string, object?> origin, DateTimeOffset observedAt)
    {
        var number = 0;
        foreach (var (list, scopes, records) in new[] { ("resourceLogs", "scopeLogs", "logRecords"), ("resourceSpans", "scopeSpans", "spans") })
        {
            foreach (var group in Array(root, list))
            {
                var resource = new Dictionary<string, object?>(origin, StringComparer.Ordinal);
                if (group.TryGetProperty("resource", out var r))
                {
                    AddAttributes(r, resource);
                }

                foreach (var scope in Array(group, scopes))
                {
                    var scopeName = scope.TryGetProperty("scope", out var s) ? Text(s, "name") : null;
                    foreach (var record in Array(scope, records))
                    {
                        if (record.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        var context = new Context(sourceId, resource, scopeName, observedAt);
                        if (records == "logRecords")
                        {
                            yield return Log(record, context, $"{idPrefix}:{++number}");
                            continue;
                        }

                        yield return Span(record, context, $"{idPrefix}:{++number}");
                        foreach (var item in Array(record, "events"))
                        {
                            yield return Event(record, item, context, $"{idPrefix}:{++number}");
                        }
                    }
                }
            }
        }
    }

    private sealed record Context(string SourceId, Dictionary<string, object?> Resource, string? Scope, DateTimeOffset ObservedAt)
    {
        public LogEntry Create(JsonElement raw, string id, string body, DateTimeOffset? time, Dictionary<string, object?> attributes)
        {
            if (Scope is { Length: > 0 })
            {
                attributes.TryAdd("otel.scope.name", Scope);
            }

            string? Known(string name) => Resource.GetValueOrDefault(name)?.ToString();
            string? Own(string name) => attributes.GetValueOrDefault(name)?.ToString();
            return new LogEntry
            {
                RecordId = id, OriginalRecordId = id, SourceId = SourceId, Body = body, Timestamp = time, ObservedTimestamp = ObservedAt,
                TraceId = Id(raw, "traceId"), SpanId = Id(raw, "spanId"),
                ServiceName = Known("service.name"), HostName = Known("host.name"), Environment = Known("deployment.environment.name") ?? Known("deployment.environment"),
                ExceptionType = Own("exception.type"), ExceptionMessage = Own("exception.message"), StackTrace = Own("exception.stacktrace"),
                CorrelationId = Own("correlation_id") ?? Own("correlation.id"),
                Resource = Resource, Attributes = attributes, RawRecord = raw.GetRawText(),
                ParseDiagnostic = time is null ? "The record has no valid time." : null, ParseProblem = time is null ? ParseProblem.UnreadTime : ParseProblem.None,
            };
        }
    }

    private static LogEntry Log(JsonElement record, Context context, string id)
    {
        var attributes = AddAttributes(record, []);
        var body = record.TryGetProperty("body", out var b) ? Value(b, 0) : null;
        var text = body switch
        {
            string s => s,
            null => Text(record, "eventName") ?? string.Empty,
            _ => JsonSerializer.Serialize(body),
        };
        if (body is IReadOnlyDictionary<string, object?> map)
        {
            foreach (var (key, value) in map)
            {
                attributes.TryAdd(key, value);
            }
        }

        var severity = Integer(record, "severityNumber") is { } n and > 0 and <= 24 ? (int)n : SeverityMapper.NumberFromText(Text(record, "severityText"));
        return context.Create(record, id, text, Time(record, "timeUnixNano") ?? Time(record, "observedTimeUnixNano"), attributes) with
        {
            SeverityNumber = severity, SeverityText = Text(record, "severityText"),
        };
    }

    private static LogEntry Span(JsonElement span, Context context, string id)
    {
        var attributes = AddAttributes(span, []);
        attributes["start_time_unix_nano"] = Integer(span, "startTimeUnixNano");
        attributes["end_time_unix_nano"] = Integer(span, "endTimeUnixNano");
        if (Id(span, "parentSpanId") is { } parent)
        {
            attributes["parent_span_id"] = parent;
        }

        if (Integer(span, "kind") is { } kind and > 0 && kind < SpanKinds.Length)
        {
            attributes["span.kind"] = SpanKinds[kind];
        }

        var failed = false;
        if (span.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object)
        {
            failed = Integer(status, "code") == 2 || Text(status, "code") == "STATUS_CODE_ERROR";
            if (Text(status, "message") is { Length: > 0 } message)
            {
                attributes["status.message"] = message;
            }
        }

        return context.Create(span, id, Text(span, "name") ?? "(span without a name)", Time(span, "startTimeUnixNano"), attributes) with
        {
            SeverityNumber = SeverityMapper.ToNumber(failed ? LogSeverity.Error : LogSeverity.Information),
        };
    }

    private static LogEntry Event(JsonElement span, JsonElement item, Context context, string id)
    {
        var name = Text(item, "name") ?? "event";
        var attributes = AddAttributes(item, []);
        attributes["span.name"] = Text(span, "name");
        if (Id(span, "parentSpanId") is { } parent)
        {
            attributes["parent_span_id"] = parent;
        }

        var isException = name == "exception";
        var body = isException && attributes.GetValueOrDefault("exception.message") is string message ? message : name;
        return context.Create(item, id, body, Time(item, "timeUnixNano"), attributes) with
        {
            TraceId = Id(span, "traceId"), SpanId = Id(span, "spanId"), SeverityNumber = SeverityMapper.ToNumber(isException ? LogSeverity.Error : LogSeverity.Information),
        };
    }

    private static IEnumerable<JsonElement> Array(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>An ID of zeros means "none" in OpenTelemetry.</summary>
    private static string? Id(JsonElement parent, string name) => Text(parent, name) is { Length: > 0 } id && id.Any(c => c != '0') ? id.ToLowerInvariant() : null;

    /// <summary>OTLP writes 64-bit numbers as text.</summary>
    private static long? Integer(JsonElement parent, string name) => parent.TryGetProperty(name, out var value) ? value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt64(out var n) => n,
        JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) => n,
        _ => null,
    } : null;

    private static DateTimeOffset? Time(JsonElement parent, string name) => Integer(parent, name) is { } nano and > 0 ? DateTimeOffset.UnixEpoch.AddTicks(nano / 100) : null;

    private static Dictionary<string, object?> AddAttributes(JsonElement parent, Dictionary<string, object?> target)
    {
        foreach (var item in Array(parent, "attributes"))
        {
            if (Text(item, "key") is { } key)
            {
                target[key] = item.TryGetProperty("value", out var value) ? Value(value, 0) : null;
            }
        }

        return target;
    }

    private static object? Value(JsonElement value, int depth)
    {
        if (value.ValueKind != JsonValueKind.Object || depth > 16)
        {
            return JsonRecordNormalizer.ToValue(value, depth);
        }

        foreach (var property in value.EnumerateObject())
        {
            switch (property.Name)
            {
                case "intValue":
                    return Integer(value, "intValue");
                case "arrayValue":
                    return Array(property.Value, "values").Select(v => Value(v, depth + 1)).ToList();
                case "kvlistValue":
                    return Array(property.Value, "values").Where(v => Text(v, "key") is not null)
                        .GroupBy(v => Text(v, "key")!).ToDictionary(g => g.Key, g => g.Last().TryGetProperty("value", out var v) ? Value(v, depth + 1) : null);
                case "stringValue" or "boolValue" or "doubleValue" or "bytesValue":
                    return JsonRecordNormalizer.ToValue(property.Value, depth);
            }
        }

        return null;
    }
}
