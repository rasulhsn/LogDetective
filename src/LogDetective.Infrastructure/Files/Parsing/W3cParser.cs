using System.Globalization;
using LogDetective.Domain.Logs;

namespace LogDetective.Infrastructure.Files.Parsing;

/// <summary>
/// W3C extended log files, as written by IIS. The <c>#Fields</c> directive names the columns and can change within a file.
/// Times are UTC by definition of the format. The level follows from the HTTP status, because the format has none.
/// </summary>
public sealed class W3cParser : IRecordParser
{
    public const string ParserId = "w3c";
    private const string FieldsDirective = "#Fields:";
    private const string DateDirective = "#Date:";

    private string[] _fields = [];
    private string? _date;
    private string? _fieldsLine;
    private string? _dateLine;

    public string Id => ParserId;

    public IReadOnlyList<string>? Header => [.. new[] { _fieldsLine, _dateLine }.OfType<string>()];

    public static bool IsFieldsDirective(string line) => line.StartsWith(FieldsDirective, StringComparison.OrdinalIgnoreCase);

    public bool IsRecordStart(string line) => true;

    public void ReadHeader(IReadOnlyList<string> firstLines)
    {
        foreach (var line in firstLines.Where(l => l.StartsWith('#')))
        {
            ReadDirective(line);
        }
    }

    public LogEntry? Parse(RawRecord record, ParseContext context)
    {
        var raw = record.Text;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (raw.StartsWith('#'))
        {
            ReadDirective(raw);
            return null;
        }

        var values = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var attributes = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] != "-")
            {
                attributes[i < _fields.Length ? _fields[i] : $"column{i + 1}"] = Value(values[i]);
            }
        }

        string? Take(string name) => attributes.Remove(name, out var value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
        string? Get(string name) => attributes.TryGetValue(name, out var value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;

        var timeText = $"{Take("date") ?? _date} {Take("time")}";
        var hasTime = DateTimeOffset.TryParse(timeText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time);
        var status = attributes.GetValueOrDefault("sc-status") as long?;
        var level = status switch
        {
            >= 500 => LogSeverity.Error,
            >= 400 => LogSeverity.Warning,
            > 0 => LogSeverity.Information,
            _ => LogSeverity.Unknown,
        };
        if (attributes.GetValueOrDefault("time-taken") is long taken)
        {
            // IIS writes milliseconds.
            attributes["duration_ms"] = taken;
        }

        var request = string.Join(' ', new[] { Get("cs-method"), Get("cs-uri-stem") }.Where(p => p is not null));
        return new LogEntry
        {
            RecordId = context.RecordId(record.FirstLineNumber),
            OriginalRecordId = context.OriginalRecordId(record.FirstLineNumber),
            SourceId = context.SourceId,
            Timestamp = hasTime ? time : null,
            ObservedTimestamp = context.ObservedAt,
            SeverityNumber = SeverityMapper.ToNumber(level),
            Body = request.Length > 0 ? status is null ? request : $"{request} {status}" : raw,
            ServiceName = Get("s-sitename"),
            HostName = Get("s-computername"),
            Resource = context.Resource,
            Attributes = attributes,
            RawRecord = raw,
            ParseDiagnostic = _fields.Length == 0 ? "The file has no #Fields line before this record."
                : values.Length != _fields.Length ? $"Expected {_fields.Length} fields but found {values.Length}."
                : hasTime ? null : "The record has no valid date and time.",
            ParseProblem = _fields.Length == 0 || values.Length != _fields.Length ? ParseProblem.InvalidContent : hasTime ? ParseProblem.None : ParseProblem.UnreadTime,
        };
    }

    private void ReadDirective(string line)
    {
        if (IsFieldsDirective(line))
        {
            _fieldsLine = line;
            _fields = line[FieldsDirective.Length..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        }
        else if (line.StartsWith(DateDirective, StringComparison.OrdinalIgnoreCase))
        {
            _dateLine = line;
            _date = line[DateDirective.Length..].Trim().Split(' ')[0];
        }
    }

    private static object Value(string text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && (text.Length == 1 || text[0] != '0') ? number : text;
}
