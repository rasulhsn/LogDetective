using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using LogDetective.Application.Common;
using LogDetective.Application.Fields;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Parsing;

namespace LogDetective.Infrastructure.Files.Parsing.Profiles;

/// <summary>Regex profiles: named groups become values.</summary>
internal sealed class RegexProfileParser(ParserProfile profile) : IRecordParser
{
    private readonly SafeRegex _pattern = SafeRegex.Create(profile.Pattern ?? string.Empty);
    private readonly SafeRegex? _recordStart =
        string.IsNullOrWhiteSpace(profile.RecordStartPattern) ? null : SafeRegex.Create(profile.RecordStartPattern);
    private readonly ProfileFieldMapper _mapper = new(profile);

    public string Id => profile.SettingValue;

    public IReadOnlyList<string>? Header => [];

    public string Revision => JsonSerializer.Serialize(profile);

    public bool IsRecordStart(string line) => (_recordStart ?? _pattern).IsMatch(line);

    public LogEntry? Parse(RawRecord record, ParseContext context)
    {
        // The pattern may describe the whole record or only its first line.
        var match = _pattern.Match(record.Text) ?? (record.Lines.Count > 1 ? _pattern.Match(record.Lines[0]) : null);
        if (match is null)
        {
            return ProfileFieldMapper.Unparsed(record, context,
                _pattern.Timeouts > 0 ? "The profile's pattern took too long on this record." : "The record does not match the profile's pattern.");
        }

        var values = new List<KeyValuePair<string, object?>>();
        foreach (var name in _pattern.GroupNames)
        {
            if (match.Groups[name] is { Success: true } group)
            {
                values.Add(new(name, group.Value));
            }
        }

        return _mapper.Build(record, context, values, source => match.Groups[source] is { Success: true } g ? g.Value : null);
    }
}

/// <summary>JSON profiles: one object per line; mappings are JSON paths.</summary>
internal sealed class JsonProfileParser(ParserProfile profile) : IRecordParser
{
    private readonly ProfileFieldMapper _mapper = new(profile);
    private readonly Dictionary<string, FieldPath> _paths = profile.Fields
        .Select(f => f.Source).Distinct(StringComparer.Ordinal).ToDictionary(s => s, FieldPath.Parse, StringComparer.Ordinal);

    public string Id => profile.SettingValue;

    public IReadOnlyList<string>? Header => [];

    public string Revision => JsonSerializer.Serialize(profile);

    public bool IsRecordStart(string line) => true;

    public LogEntry? Parse(RawRecord record, ParseContext context)
    {
        if (string.IsNullOrWhiteSpace(record.Text))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(record.Text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ProfileFieldMapper.Unparsed(record, context, $"Expected a JSON object but found {root.ValueKind}.");
            }

            var values = root.EnumerateObject().Select(p => new KeyValuePair<string, object?>(p.Name, JsonRecordNormalizer.ToValue(p.Value, 0)));
            return _mapper.Build(record, context, values,
                source => _paths[source].TryRead(root, out var value) ? JsonRecordNormalizer.ToValue(value, 0) : null);
        }
        catch (JsonException ex)
        {
            return ProfileFieldMapper.Unparsed(record, context, $"Invalid JSON: {ex.Message}");
        }
    }
}

/// <summary>
/// XML profiles: one element per record, starting on its own line. External entities and DTDs are never processed.
/// Mappings are paths of local names; the last step may be an attribute: <c>System/TimeCreated/@SystemTime</c>.
/// </summary>
internal sealed class XmlProfileParser(ParserProfile profile) : IRecordParser
{
    private readonly string _element = profile.RecordElement ?? string.Empty;
    private readonly ProfileFieldMapper _mapper = new(profile);

    public string Id => profile.SettingValue;

    public IReadOnlyList<string>? Header => [];

    public string Revision => JsonSerializer.Serialize(profile);

    public bool IsRecordStart(string line) => FindStart(line) >= 0;

    public LogEntry? Parse(RawRecord record, ParseContext context)
    {
        var text = record.Text;
        var start = FindStart(text);
        if (start < 0)
        {
            return null; // the XML declaration or the opening root element
        }

        try
        {
            var element = ReadElement(text[start..]);
            var values = element.Attributes().Where(a => !a.IsNamespaceDeclaration)
                .Select(a => new KeyValuePair<string, object?>("@" + a.Name.LocalName, a.Value))
                .Concat(element.Elements().Where(e => !e.HasElements).Select(e => new KeyValuePair<string, object?>(e.Name.LocalName, e.Value)));
            return _mapper.Build(record, context, values, source => Read(element, source));
        }
        catch (XmlException ex)
        {
            return ProfileFieldMapper.Unparsed(record, context, $"Invalid XML: {ex.Message}");
        }
    }

    private static string? Read(XElement element, string path)
    {
        var current = element;
        foreach (var step in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (step.StartsWith('@'))
            {
                return current.Attributes().FirstOrDefault(a => a.Name.LocalName == step[1..])?.Value;
            }

            if (current.Elements().FirstOrDefault(e => e.Name.LocalName == step) is not { } next)
            {
                return null;
            }

            current = next;
        }

        return current.Value;
    }

    /// <summary>Reads the first element and ignores what follows it, such as the closing root element.</summary>
    private static XElement ReadElement(string text)
    {
        // log4j writes prefixes without declaring them; each unknown prefix gets a placeholder namespace.
        var names = new NameTable();
        var context = new XmlParserContext(names, new PlaceholderNamespaces(names), null, XmlSpace.None);
        var settings = new XmlReaderSettings
        {
            ConformanceLevel = ConformanceLevel.Fragment,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024,
        };
        using var reader = XmlReader.Create(new StringReader(text), settings, context);
        reader.MoveToContent();
        return (XElement)XNode.ReadFrom(reader);
    }

    private int FindStart(string text)
    {
        for (var open = text.IndexOf('<'); open >= 0; open = text.IndexOf('<', open + 1))
        {
            var name = text.AsSpan(open + 1);
            var end = name.IndexOfAny(" \t\r\n/>");
            name = end < 0 ? name : name[..end];
            var colon = name.IndexOf(':');
            if (name[(colon + 1)..].SequenceEqual(_element))
            {
                return open;
            }
        }

        return -1;
    }

    private sealed class PlaceholderNamespaces(XmlNameTable names) : XmlNamespaceManager(names)
    {
        public override string? LookupNamespace(string prefix) =>
            base.LookupNamespace(prefix) ?? (prefix.Length == 0 ? null : "urn:undeclared:" + prefix);
    }
}

/// <summary>Turns extracted values into a <see cref="LogEntry"/> using the profile's field mappings.</summary>
internal sealed class ProfileFieldMapper(ParserProfile profile)
{
    /// <summary>Without mappings, values whose names are well known are recognised by name.</summary>
    private static string? ImpliedTarget(string source) => FieldAliases.Suggest(source.TrimStart('@')) switch
    {
        "Timestamp" => "timestamp",
        "SeverityText" => "level",
        "Body" => "message",
        "TraceId" => "trace_id",
        "SpanId" => "span_id",
        "CorrelationId" => "correlation_id",
        "ServiceName" => "service",
        "HostName" => "host",
        "Environment" => "environment",
        "Exception" => "stack_trace",
        "ExceptionType" => "exception_type",
        "ExceptionMessage" => "exception_message",
        _ => null,
    };

    public LogEntry Build(
        RawRecord record, ParseContext context, IEnumerable<KeyValuePair<string, object?>> values, Func<string, object?> read)
    {
        var normalized = new Dictionary<string, object>(StringComparer.Ordinal);
        var attributes = new Dictionary<string, object?>(StringComparer.Ordinal);
        var mapped = new HashSet<string>(StringComparer.Ordinal);

        void Assign(string target, object? value)
        {
            if (value is null or "")
            {
                return;
            }

            if (FieldResolver.Find(target) is { } field && IsAssignable(field.Name))
            {
                normalized.TryAdd(field.Name, value);
            }
            else
            {
                attributes[target] = value;
            }
        }

        foreach (var mapping in profile.Fields)
        {
            mapped.Add(mapping.Source);
            Assign(mapping.Target, read(mapping.Source));
        }

        foreach (var (name, value) in values)
        {
            if (!mapped.Contains(name))
            {
                Assign(ImpliedTarget(name) ?? name.TrimStart('@'), value);
            }
        }

        string? Text(string name) => normalized.TryGetValue(name, out var value) ? value as string ?? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : null;

        string? diagnostic = record.IsTruncated ? "Record exceeded the multiline size limit and was truncated." : null;
        DateTimeOffset? timestamp = null;
        if (Text("timestamp") is { } timestampText)
        {
            timestamp = ParseTimestamp(timestampText, context.AssumeUtcForUnzoned);
            if (timestamp is null)
            {
                diagnostic ??= $"The timestamp '{Shorten(timestampText)}' matches no known format.";
            }
        }

        var levelText = Text("level")?.Trim();
        var mappedLevel = levelText is not null && profile.LevelMap.FirstOrDefault(p => p.Key.Equals(levelText, StringComparison.OrdinalIgnoreCase)) is { Value: { } level }
            ? level
            : levelText;
        var exception = ExceptionExtractor.Extract(record.Lines);
        var stack = Text("stack_trace");

        return new LogEntry
        {
            RecordId = context.RecordId(record.FirstLineNumber),
            OriginalRecordId = context.OriginalRecordId(record.FirstLineNumber),
            SourceId = context.SourceId,
            Timestamp = timestamp,
            ObservedTimestamp = context.ObservedAt,
            SeverityText = levelText,
            SeverityNumber = SeverityMapper.NumberFromText(mappedLevel),
            Body = Text("message") ?? record.Text,
            TraceId = Text("trace_id"),
            SpanId = Text("span_id"),
            CorrelationId = Text("correlation_id"),
            ServiceName = Text("service"),
            HostName = Text("host"),
            Environment = Text("environment"),
            ExceptionType = Text("exception_type") ?? exception?.Type,
            ExceptionMessage = Text("exception_message") ?? exception?.Message,
            StackTrace = stack ?? exception?.StackTrace,
            Resource = context.Resource,
            Attributes = attributes.Count == 0 ? LogEntry.EmptyFields : attributes,
            RawRecord = record.Text,
            ParseDiagnostic = diagnostic, ParseProblem = record.IsTruncated ? ParseProblem.SizeLimit : diagnostic is null ? ParseProblem.None : ParseProblem.UnreadTime,
        };
    }

    public static LogEntry Unparsed(RawRecord record, ParseContext context, string reason) => new()
    {
        RecordId = context.RecordId(record.FirstLineNumber),
        OriginalRecordId = context.OriginalRecordId(record.FirstLineNumber),
        SourceId = context.SourceId,
        Body = record.Text,
        RawRecord = record.Text,
        ObservedTimestamp = context.ObservedAt,
        Resource = context.Resource,
        ParseDiagnostic = reason, ParseProblem = ParseProblem.OtherFormat,
    };

    private DateTimeOffset? ParseTimestamp(string text, bool assumeUtc)
    {
        var styles = System.Globalization.DateTimeStyles.AllowWhiteSpaces |
                     (assumeUtc ? System.Globalization.DateTimeStyles.AssumeUniversal : System.Globalization.DateTimeStyles.AssumeLocal);
        if (profile.TimestampFormats.Count > 0 &&
            DateTimeOffset.TryParseExact(text.Trim(), [.. profile.TimestampFormats], System.Globalization.CultureInfo.InvariantCulture, styles, out var exact))
        {
            return exact;
        }

        return TimestampParser.TryParse(text, assumeUtc, out var value) ? value : null;
    }

    /// <summary>Calculated fields cannot be set by a parser; a mapping to one creates an attribute instead.</summary>
    private static bool IsAssignable(string field) => field is
        "timestamp" or "level" or "message" or "service" or "host" or "environment" or "correlation_id" or "trace_id" or
        "span_id" or "exception_type" or "exception_message" or "stack_trace";

    private static string Shorten(string text) => text.Length <= 60 ? text : text[..60] + "…";
}
