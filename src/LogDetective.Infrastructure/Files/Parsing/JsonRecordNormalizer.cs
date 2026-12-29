using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LogDetective.Application.Common;
using LogDetective.Domain.Logs;

namespace LogDetective.Infrastructure.Files.Parsing;

/// <summary>
/// Converts one structured JSON log object into a <see cref="LogEntry"/>. Understands Serilog CLEF (@t, @mt, @l,
/// @x), Elastic Common Schema / OpenTelemetry style nested names (log.level, service.name) and common flat names.
/// Unknown fields are preserved as attributes; the raw JSON is always kept.
/// </summary>
public static partial class JsonRecordNormalizer
{
    private const int MaxFlattenDepth = 4;

    public static LogEntry Normalize(JsonElement root, string raw, string recordId, string originalRecordId, ParseContext context)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return new LogEntry
            {
                RecordId = recordId,
                OriginalRecordId = originalRecordId,
                SourceId = context.SourceId,
                Body = raw,
                RawRecord = raw,
                ObservedTimestamp = context.ObservedAt,
                Resource = context.Resource,
                ParseDiagnostic = $"Expected a JSON object but found {root.ValueKind}.", ParseProblem = ParseProblem.OtherFormat,
            };
        }

        var flat = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        Flatten(root, null, 0, flat);
        var consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? Take(IReadOnlyList<string> aliases)
        {
            foreach (var alias in aliases)
            {
                if (flat.TryGetValue(alias, out var element) && element.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    consumed.Add(alias);
                    return element.ValueKind == JsonValueKind.String ? element.GetString() : element.GetRawText();
                }
            }

            return null;
        }

        DateTimeOffset? timestamp = null;
        string? diagnostic = null;
        foreach (var alias in FieldAliases.Timestamp)
        {
            if (!flat.TryGetValue(alias, out var element))
            {
                continue;
            }

            consumed.Add(alias);
            if (TimestampParser.TryParse(element, context.AssumeUtcForUnzoned, out var ts))
            {
                timestamp = ts;
            }
            else
            {
                diagnostic = $"Timestamp field '{alias}' could not be parsed.";
            }

            break;
        }

        var severityText = Take(FieldAliases.Severity);
        var isClef = flat.ContainsKey("@t") || flat.ContainsKey("@mt");
        if (severityText is null && isClef)
        {
            // CLEF: an absent @l means Information.
            severityText = "Information";
        }

        var body = Take(["@m", "message", "Message", "msg", "RenderedMessage", "body", "Body", "text", "log"]);
        if (body is null && flat.TryGetValue("@mt", out var template) && template.ValueKind == JsonValueKind.String)
        {
            consumed.Add("@mt");
            body = RenderTemplate(template.GetString()!, root);
        }

        var exceptionText = Take(FieldAliases.Exception);
        var exceptionType = Take(FieldAliases.ExceptionType);
        var exceptionMessage = Take(FieldAliases.ExceptionMessage);
        string? stackTrace = null;
        if (exceptionText is not null)
        {
            var extracted = ExceptionExtractor.Extract(exceptionText);
            exceptionType ??= extracted?.Type;
            exceptionMessage ??= extracted?.Message;
            stackTrace = extracted?.StackTrace ?? (exceptionText.Contains('\n') ? exceptionText : null);
            if (exceptionType is null && extracted is null)
            {
                exceptionMessage ??= exceptionText;
            }
        }

        var traceId = Take(FieldAliases.TraceId);
        var spanId = Take(FieldAliases.SpanId);
        var correlationId = Take(FieldAliases.CorrelationId);
        var service = Take(FieldAliases.ServiceName);
        var host = Take(FieldAliases.HostName);
        var environment = Take(FieldAliases.Environment);

        var attributes = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!consumed.Contains(property.Name))
            {
                attributes[property.Name] = ToValue(property.Value, 0);
            }
        }

        return new LogEntry
        {
            RecordId = recordId,
            OriginalRecordId = originalRecordId,
            SourceId = context.SourceId,
            Timestamp = timestamp,
            ObservedTimestamp = context.ObservedAt,
            SeverityText = severityText,
            SeverityNumber = SeverityMapper.NumberFromText(severityText),
            Body = body ?? exceptionMessage ?? raw,
            TraceId = traceId,
            SpanId = spanId,
            CorrelationId = correlationId,
            ExceptionType = exceptionType,
            ExceptionMessage = exceptionMessage,
            StackTrace = stackTrace,
            ServiceName = service,
            HostName = host,
            Environment = environment,
            Resource = context.Resource,
            Attributes = attributes.Count == 0 ? LogEntry.EmptyFields : attributes,
            RawRecord = raw,
            ParseDiagnostic = diagnostic, ParseProblem = diagnostic is null ? ParseProblem.None : ParseProblem.UnreadTime,
        };
    }

    /// <summary>Converts JSON into plain CLR values (string, long, double, bool, dictionaries, lists).</summary>
    public static object? ToValue(JsonElement element, int depth) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var l) ? (object)l : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.Array when depth < 16 => element.EnumerateArray().Select(e => ToValue(e, depth + 1)).ToList(),
        JsonValueKind.Object when depth < 16 => element.EnumerateObject()
            .GroupBy(p => p.Name)
            .ToDictionary(g => g.Key, g => ToValue(g.Last().Value, depth + 1)),
        _ => element.GetRawText(),
    };

    private static void Flatten(JsonElement element, string? prefix, int depth, Dictionary<string, JsonElement> flat)
    {
        foreach (var property in element.EnumerateObject())
        {
            var name = prefix is null ? property.Name : $"{prefix}.{property.Name}";
            if (property.Value.ValueKind == JsonValueKind.Object && depth < MaxFlattenDepth)
            {
                Flatten(property.Value, name, depth + 1, flat);
            }
            else
            {
                flat.TryAdd(name, property.Value);
            }

            // OpenTelemetry JSON nests resource/attributes: expose "service.name" for "resource.service.name".
            if (prefix is "resource" or "attributes" or "Properties" or "fields" or "labels" &&
                property.Value.ValueKind != JsonValueKind.Object)
            {
                flat.TryAdd(property.Name, property.Value);
            }
        }
    }

    /// <summary>Renders a Serilog message template ("{Name}", "{@Obj}", "{Value:format}") from the event properties.</summary>
    private static string RenderTemplate(string template, JsonElement root)
    {
        return TemplateTokenRegex().Replace(template, match =>
        {
            var name = match.Groups["name"].Value;
            if (root.TryGetProperty(name, out var value))
            {
                return value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
            }

            return match.Value;
        });
    }

    [GeneratedRegex(@"\{[@$]?(?<name>[A-Za-z_][\w]*)(?:,[^}:]*)?(?::[^}]*)?\}")]
    private static partial Regex TemplateTokenRegex();
}
