using System.Text.Json;
using LogDetective.Domain.Logs;
using LogDetective.Infrastructure.Files.Parsing;

namespace LogDetective.Infrastructure.Common;

/// <summary>
/// Normalizes a record of text received from a remote source (a Loki line, a Docker log record): JSON objects go
/// through the structured normalizer, anything else through the plain-text parser. The record's own timestamp wins;
/// the transport timestamp (when the source received the line) is used only when the text has none.
/// </summary>
internal static class TextRecordNormalizer
{
    private static readonly PlainTextParser Parser = new(headerMode: true);

    public static LogEntry Normalize(
        IReadOnlyList<string> lines,
        DateTimeOffset? transportTimestamp,
        string recordId,
        string originalRecordId,
        ParseContext context,
        IReadOnlyDictionary<string, object?>? extraAttributes = null)
    {
        var first = lines.Count > 0 ? lines[0] : string.Empty;
        LogEntry entry;
        if (lines.Count == 1 && TryParseObject(first) is { } document)
        {
            using (document)
            {
                entry = JsonRecordNormalizer.Normalize(document.RootElement, first, recordId, originalRecordId, context);
            }
        }
        else
        {
            var raw = new RawRecord(1);
            foreach (var line in lines)
            {
                raw.Add(line, int.MaxValue, int.MaxValue);
            }

            entry = Parser.Parse(raw, context)! with { RecordId = recordId, OriginalRecordId = originalRecordId };
        }

        if (entry.Timestamp is null && transportTimestamp is not null)
        {
            entry = entry with { Timestamp = transportTimestamp };
        }

        if (extraAttributes is { Count: > 0 })
        {
            var merged = new Dictionary<string, object?>(entry.Attributes, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in extraAttributes)
            {
                merged.TryAdd(key, value);
            }

            entry = entry with { Attributes = merged };
        }

        return entry;
    }

    private static JsonDocument? TryParseObject(string line)
    {
        var trimmed = line.AsSpan().TrimStart();
        if (trimmed.Length < 2 || trimmed[0] != '{')
        {
            return null;
        }

        try
        {
            var document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
        }
        catch (JsonException)
        {
            // Not JSON after all: treated as plain text.
        }

        return null;
    }
}
