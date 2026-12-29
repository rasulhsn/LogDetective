using LogDetective.Application.Common;
using LogDetective.Domain.Logs;

namespace LogDetective.Infrastructure.Files.Parsing;

/// <summary>
/// CSV with a header row. Columns are mapped to normalized fields by name; other columns become attributes.
/// Quoted fields may span several lines (RFC 4180).
/// </summary>
public sealed class CsvParser : IRecordParser
{
    public const string ParserId = "csv";

    private string? _headerLine;
    private string[]? _header;
    private string?[]? _mapping;
    private char _delimiter;
    private bool _insideQuotes;

    public CsvParser(char delimiter = '\0')
    {
        _delimiter = delimiter;
    }

    public string Id => ParserId;

    public IReadOnlyList<string>? Header => _headerLine is null ? [] : [_headerLine];

    public static char DetectDelimiter(string headerLine)
    {
        char[] candidates = [',', ';', '\t', '|'];
        return candidates.OrderByDescending(c => headerLine.Count(ch => ch == c)).First();
    }

    public void ReadHeader(IReadOnlyList<string> firstLines)
    {
        if (_header is null && firstLines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) is { } line)
        {
            UseHeader(line);
        }
    }

    /// <summary>Tracks quote balance so a quoted multi-line field stays in one record.</summary>
    public bool IsRecordStart(string line)
    {
        var start = !_insideQuotes;
        foreach (var c in line)
        {
            if (c == '"')
            {
                _insideQuotes = !_insideQuotes;
            }
        }

        return start;
    }

    private void UseHeader(string line)
    {
        if (_delimiter == '\0')
        {
            _delimiter = DetectDelimiter(line);
        }

        _headerLine = line;
        _header = Split(line, _delimiter).Select(f => f.Trim()).ToArray();
        _mapping = _header.Select(FieldAliases.Suggest).ToArray();
    }

    public LogEntry? Parse(RawRecord record, ParseContext context)
    {
        var raw = record.Text;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (_header is null)
        {
            UseHeader(raw);
            return null;
        }

        var fields = Split(raw, _delimiter);

        string? Get(string canonical)
        {
            for (var i = 0; i < _mapping!.Length && i < fields.Count; i++)
            {
                if (_mapping[i] == canonical && !string.IsNullOrEmpty(fields[i]))
                {
                    return fields[i];
                }
            }

            return null;
        }

        DateTimeOffset? timestamp = null;
        string? diagnostic = null;
        var problem = ParseProblem.None;
        if (Get("Timestamp") is { } tsText)
        {
            if (TimestampParser.TryParse(tsText, context.AssumeUtcForUnzoned, out var ts))
            {
                timestamp = ts;
            }
            else
            {
                diagnostic = $"Timestamp '{tsText}' could not be parsed.";
                problem = ParseProblem.UnreadTime;
            }
        }

        if (fields.Count != _header.Length)
        {
            diagnostic = $"Expected {_header.Length} columns but found {fields.Count}.";
            problem = ParseProblem.InvalidContent;
        }

        var attributes = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (var i = 0; i < fields.Count; i++)
        {
            var name = i < _header.Length ? _header[i] : $"column{i + 1}";
            if (i >= _mapping!.Length || _mapping[i] is null)
            {
                attributes[name] = fields[i];
            }
        }

        var exceptionText = Get("Exception");
        var exception = exceptionText is null ? null : ExceptionExtractor.Extract(exceptionText);
        var severityText = Get("SeverityText");

        return new LogEntry
        {
            RecordId = context.RecordId(record.FirstLineNumber),
            OriginalRecordId = context.OriginalRecordId(record.FirstLineNumber),
            SourceId = context.SourceId,
            Timestamp = timestamp,
            ObservedTimestamp = context.ObservedAt,
            SeverityText = severityText,
            SeverityNumber = SeverityMapper.NumberFromText(severityText),
            Body = Get("Body") ?? Get("ExceptionMessage") ?? raw,
            TraceId = Get("TraceId"),
            SpanId = Get("SpanId"),
            CorrelationId = Get("CorrelationId"),
            ExceptionType = Get("ExceptionType") ?? exception?.Type,
            ExceptionMessage = Get("ExceptionMessage") ?? exception?.Message,
            StackTrace = exception?.StackTrace,
            ServiceName = Get("ServiceName"),
            HostName = Get("HostName"),
            Environment = Get("Environment"),
            Resource = context.Resource,
            Attributes = attributes.Count == 0 ? LogEntry.EmptyFields : attributes,
            RawRecord = raw,
            ParseDiagnostic = diagnostic, ParseProblem = problem,
        };
    }

    public static List<string> Split(string line, char delimiter)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == delimiter)
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        result.Add(current.ToString());
        return result;
    }
}
