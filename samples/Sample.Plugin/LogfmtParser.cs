using System.Globalization;
using System.Text;
using LogDetective.Application.Parsing;
using LogDetective.Domain.Logs;

namespace Sample.Plugin;

public sealed class LogfmtParserProvider : IRecordParserProvider
{
    public IReadOnlyList<ParserDescriptor> Available { get; } = [new(LogfmtParser.ParserId, "logfmt (key=value)")];

    public IRecordParser? TryCreate(ParserRequest request) => request.Format.ParserId == LogfmtParser.ParserId ? new LogfmtParser() : null;
}

/// <summary>Lines such as <c>ts=2026-01-01T10:00:00Z level=info msg="order received" order=7</c>.</summary>
public sealed class LogfmtParser : IRecordParser
{
    public const string ParserId = SamplePlugin.Id + ".logfmt";

    public string Id => ParserId;

    public bool IsRecordStart(string line) => line.Length > 0 && !char.IsWhiteSpace(line[0]);

    public LogEntry? Parse(RawRecord record, ParseContext context)
    {
        var values = Split(record.Lines[0]);
        if (values.Count == 0 && string.IsNullOrWhiteSpace(record.Text))
        {
            return null;
        }

        var time = Take(values, "ts", "time", "timestamp");
        var level = Take(values, "level", "lvl", "severity");
        var hasTime = DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, context.AssumeUtcForUnzoned ? DateTimeStyles.AssumeUniversal : DateTimeStyles.AssumeLocal, out var timestamp);
        return new LogEntry
        {
            SourceId = context.SourceId,
            RecordId = context.RecordId(record.FirstLineNumber),
            OriginalRecordId = context.OriginalRecordId(record.FirstLineNumber),
            Timestamp = hasTime ? timestamp : null,
            ObservedTimestamp = context.ObservedAt,
            SeverityText = level,
            SeverityNumber = SeverityMapper.NumberFromText(level),
            ServiceName = Take(values, "service", "app"),
            TraceId = Take(values, "trace_id", "traceid"),
            Body = Take(values, "msg", "message") ?? record.Text,
            Attributes = values.ToDictionary(v => v.Key, object? (v) => v.Value),
            Resource = context.Resource,
            RawRecord = record.Text,
            // Say what could not be read instead of guessing it.
            ParseDiagnostic = hasTime ? null : "No timestamp was found.",
        };
    }

    private static string? Take(Dictionary<string, string> values, params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
        {
            if (values.Remove(name, out var value))
            {
                return value;
            }
        }

        return null;
    }

    private static Dictionary<string, string> Split(string line)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < line.Length;)
        {
            while (i < line.Length && line[i] == ' ')
            {
                i++;
            }

            var start = i;
            while (i < line.Length && line[i] is not ('=' or ' '))
            {
                i++;
            }

            if (i == line.Length || line[i] == ' ' || i == start)
            {
                i++;
                continue;
            }

            var key = line[start..i++];
            var value = new StringBuilder();
            if (i < line.Length && line[i] == '"')
            {
                for (i++; i < line.Length && line[i] != '"'; i++)
                {
                    if (line[i] == '\\' && i + 1 < line.Length)
                    {
                        i++;
                    }

                    value.Append(line[i]);
                }

                i++;
            }
            else
            {
                for (; i < line.Length && line[i] != ' '; i++)
                {
                    value.Append(line[i]);
                }
            }

            values[key] = value.ToString();
        }

        return values;
    }
}
