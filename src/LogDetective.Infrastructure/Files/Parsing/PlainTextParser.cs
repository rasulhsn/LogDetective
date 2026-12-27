using System.Text.RegularExpressions;
using LogDetective.Application.Common;
using LogDetective.Domain.Logs;

namespace LogDetective.Infrastructure.Files.Parsing;

/// <summary>
/// Generic timestamp/severity text parser covering common .NET (Serilog, NLog, log4net, Microsoft console),
/// Java (log4j/logback) and Python formats. Lines that do not start a record (stack frames, indented text)
/// are attached to the previous record.
/// </summary>
public sealed partial class PlainTextParser : IRecordParser
{
    public const string ParserId = "plaintext";

    private readonly SafeRegex? _customRecordStart;
    private readonly bool _headerMode;

    /// <param name="headerMode">
    /// True when sampled lines start with a timestamp or level: only such lines start records.
    /// False: every non-continuation line is a record.
    /// </param>
    /// <param name="customRecordStart">User-defined record start pattern (FR-012).</param>
    public PlainTextParser(bool headerMode, SafeRegex? customRecordStart = null)
    {
        _headerMode = headerMode;
        _customRecordStart = customRecordStart;
    }

    public string Id => ParserId;

    public IReadOnlyList<string>? Header => [];

    /// <summary>True when the line starts with a recognisable timestamp or severity header.</summary>
    public static bool HasHeader(string line) =>
        TimestampParser.LeadingTimestampRegex().IsMatch(line) ||
        LeadingLevelRegex().IsMatch(line) ||
        TimeOnlyHeaderRegex().IsMatch(line) ||
        MicrosoftConsoleRegex().IsMatch(line);

    public bool IsRecordStart(string line)
    {
        if (_customRecordStart is not null)
        {
            return _customRecordStart.IsMatch(line);
        }

        if (_headerMode)
        {
            return HasHeader(line);
        }

        return !ExceptionExtractor.IsContinuationLine(line);
    }

    public LogEntry? Parse(RawRecord record, ParseContext context)
    {
        var lines = record.Lines;
        var first = lines.Count > 0 ? lines[0] : string.Empty;
        var raw = record.Text;
        var rest = first.AsSpan();

        DateTimeOffset? timestamp = null;
        string? severityText = null;

        var tsMatch = TimestampParser.LeadingTimestampRegex().Match(first);
        if (tsMatch.Success && TimestampParser.TryParse(tsMatch.Groups["ts"].Value, context.AssumeUtcForUnzoned, out var ts))
        {
            timestamp = ts;
            rest = rest[tsMatch.Length..];
        }

        var restText = rest.ToString();
        // Without a timestamp only an upper-case or bracketed level counts, so prose such as
        // "Information about..." is not mistaken for a severity.
        var levelMatch = timestamp is not null
            ? LevelAfterTimestampRegex().Match(restText)
            : TimeOnlyHeaderRegex().Match(restText) is { Success: true } timeOnly ? timeOnly : LeadingLevelRegex().Match(restText);
        if (levelMatch.Success)
        {
            severityText = levelMatch.Groups["lvl"].Value;
            restText = restText[levelMatch.Length..];
        }
        else if (MicrosoftConsoleRegex().Match(restText) is { Success: true } console)
        {
            severityText = console.Groups["lvl"].Value;
            restText = restText[console.Length..];
        }

        // "[Category]" or "Category:" style logger names directly after the level are kept as message text.
        var message = restText.TrimStart(' ', '-', '|', ':', '\t');

        Dictionary<string, object?>? attributes = null;
        string? traceId = null, spanId = null, correlationId = null, service = null, host = null, environment = null;
        foreach (Match kv in KeyValueRegex().Matches(first))
        {
            var key = kv.Groups["k"].Value;
            var value = kv.Groups["v"].Value.Trim('"');
            if (value.Length == 0)
            {
                continue;
            }

            switch (FieldAliases.Suggest(key))
            {
                case "TraceId": traceId ??= value; break;
                case "SpanId": spanId ??= value; break;
                case "CorrelationId": correlationId ??= value; break;
                case "ServiceName": service ??= value; break;
                case "HostName": host ??= value; break;
                case "Environment": environment ??= value; break;
                case "SeverityText" when severityText is null: severityText = value; break;
            }

            attributes ??= new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            attributes.TryAdd(key, value);
        }

        var exception = ExceptionExtractor.Extract(lines);
        var body = lines.Count == 1
            ? (message.Length == first.Length ? first : message)
            : message.Length > 0 ? message : first;

        string? diagnostic = null;
        if (record.IsTruncated)
        {
            diagnostic = "Record exceeded the multiline size limit and was truncated.";
        }

        return new LogEntry
        {
            RecordId = context.RecordId(record.FirstLineNumber),
            OriginalRecordId = context.OriginalRecordId(record.FirstLineNumber),
            SourceId = context.SourceId,
            Timestamp = timestamp,
            ObservedTimestamp = context.ObservedAt,
            SeverityText = severityText,
            SeverityNumber = SeverityMapper.NumberFromText(severityText),
            Body = body,
            RawRecord = raw,
            ExceptionType = exception?.Type,
            ExceptionMessage = exception?.Message,
            StackTrace = exception?.StackTrace,
            TraceId = traceId,
            SpanId = spanId,
            CorrelationId = correlationId,
            ServiceName = service,
            HostName = host,
            Environment = environment,
            Resource = context.Resource,
            Attributes = attributes ?? LogEntry.EmptyFields,
            ParseDiagnostic = diagnostic,
        };
    }

    private const string Levels =
        "TRACE|TRCE|TRC|VERBOSE|VRB|DEBUG|DBUG|DBG|INFO|INFORMATION|INF|NOTICE|WARN|WARNING|WRN|ERROR|ERR|EROR|FAIL|FATAL|FTL|CRITICAL|CRIT|CRT|SEVERE";

    [GeneratedRegex(@"^\s*[\[\(<|]?\s*(?<lvl>" + Levels + @")\b\s*[\]\)>|:]?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LevelAfterTimestampRegex();

    [GeneratedRegex(@"^[\[\(<]?(?<lvl>" + Levels + @")[\]\)>:]?\s", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingLevelRegex();

    /// <summary>Serilog console default "[10:15:00 INF] ...": the time has no date, so no timestamp is derived.</summary>
    [GeneratedRegex(@"^\[\d{2}:\d{2}:\d{2}(?:\.\d+)?\s+(?<lvl>" + Levels + @")\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TimeOnlyHeaderRegex();

    /// <summary>Microsoft.Extensions.Logging console format: "fail: Category[0]".</summary>
    [GeneratedRegex(@"^\s*(?<lvl>trce|dbug|info|warn|fail|crit):\s", RegexOptions.CultureInvariant)]
    private static partial Regex MicrosoftConsoleRegex();

    [GeneratedRegex(@"(?<![\w.\-])(?<k>[A-Za-z_][\w.\-]{0,63})=(?<v>""[^""]{0,512}""|[^\s,;""\]\)]{1,512})", RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueRegex();
}
