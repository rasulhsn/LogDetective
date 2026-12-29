using System.Text.Json;
using LogDetective.Domain.Logs;
using LogDetective.Infrastructure.OpenTelemetry;

namespace LogDetective.Infrastructure.Files.Parsing;

/// <summary>JSON Lines / NDJSON: one JSON object per line. Malformed lines become diagnostic records.</summary>
public sealed class JsonLinesParser : IRecordParser
{
    public const string ParserId = "jsonl";

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 64,
    };

    public string Id => ParserId;

    public IReadOnlyList<string>? Header => [];

    /// <summary>Every non-empty line is its own record.</summary>
    public bool IsRecordStart(string line) => true;

    public LogEntry? Parse(RawRecord record, ParseContext context)
    {
        var raw = record.Text;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(raw, DocumentOptions);
            if (OtlpReader.IsExport(document.RootElement))
            {
                // One line holds a whole batch, so it cannot be shown as one record.
                return new LogEntry
                {
                    RecordId = context.RecordId(record.FirstLineNumber), OriginalRecordId = context.OriginalRecordId(record.FirstLineNumber), SourceId = context.SourceId,
                    Body = raw, RawRecord = raw, ObservedTimestamp = context.ObservedAt, Resource = context.Resource,
                    ParseDiagnostic = "This is an export of OpenTelemetry (OTLP JSON). Add the file as a source of the type \"OpenTelemetry (OTLP)\" to see its records.", ParseProblem = ParseProblem.OtherFormat,
                };
            }

            return JsonRecordNormalizer.Normalize(
                document.RootElement,
                raw,
                context.RecordId(record.FirstLineNumber),
                context.OriginalRecordId(record.FirstLineNumber),
                context);
        }
        catch (JsonException ex)
        {
            // A malformed line never stops the file; the raw text is preserved (section 15.4).
            return new LogEntry
            {
                RecordId = context.RecordId(record.FirstLineNumber),
                OriginalRecordId = context.OriginalRecordId(record.FirstLineNumber),
                SourceId = context.SourceId,
                Body = raw,
                RawRecord = raw,
                ObservedTimestamp = context.ObservedAt,
                Resource = context.Resource,
                ParseDiagnostic = $"Invalid JSON: {ex.Message}", ParseProblem = ParseProblem.InvalidContent,
            };
        }
    }
}
