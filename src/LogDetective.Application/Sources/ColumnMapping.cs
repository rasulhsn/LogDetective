using System.Text.Json;
using LogDetective.Application.Common;

namespace LogDetective.Application.Sources;

/// <summary>
/// Maps database columns to normalized log fields (FR-020). Stored as a JSON object
/// <c>{"Timestamp": "CreatedAt", "Body": "Message", ...}</c> in the source configuration.
/// </summary>
public sealed class ColumnMapping
{
    /// <summary>Setting that a source has when the user must confirm the mapping.</summary>
    public const string ConfirmedSetting = "mappingConfirmed";

    public const string Timestamp = "Timestamp";
    public const string Severity = "SeverityText";
    public const string Body = "Body";
    public const string Exception = "Exception";
    public const string ExceptionType = "ExceptionType";
    public const string ExceptionMessage = "ExceptionMessage";
    public const string TraceId = "TraceId";
    public const string SpanId = "SpanId";
    public const string CorrelationId = "CorrelationId";
    public const string ServiceName = "ServiceName";
    public const string HostName = "HostName";
    public const string Environment = "Environment";

    /// <summary>A unique, orderable column used for keyset pagination together with the timestamp.</summary>
    public const string RecordId = "RecordId";

    public static readonly IReadOnlyList<(string Field, string Label)> Targets =
    [
        (Timestamp, "Timestamp (required)"),
        (Body, "Message (required)"),
        (Severity, "Level"),
        (RecordId, "Unique ID (for paging)"),
        (Exception, "Exception / stack trace"),
        (ExceptionType, "Exception type"),
        (ExceptionMessage, "Exception message"),
        (TraceId, "Trace ID"),
        (SpanId, "Span ID"),
        (CorrelationId, "Correlation ID"),
        (ServiceName, "Service"),
        (HostName, "Host"),
        (Environment, "Environment"),
    ];

    private static readonly string[] TimestampNames = ["CreatedAt", "created_at", "CreatedOn", "created_on", "LoggedAt", "logged_at", "Logged", "EventTime", "event_time", "LogDate", "log_date"];
    private static readonly string[] IdNames = ["id", "logid", "log_id", "eventid", "event_id", "rowid", "row_id", "sequence", "seq"];
    private static readonly string[] OrderableIdTypes = ["int", "bigint", "smallint", "integer", "serial", "bigserial", "numeric", "decimal", "uniqueidentifier", "uuid"];
    private static readonly string[] DateTypes = ["datetime", "datetime2", "datetimeoffset", "smalldatetime", "date", "timestamp", "timestamptz",
        "timestamp with time zone", "timestamp without time zone"];

    private readonly Dictionary<string, string> _columnsByField;

    public ColumnMapping(IReadOnlyDictionary<string, string> columnsByField)
    {
        _columnsByField = new Dictionary<string, string>(columnsByField.Where(p => !string.IsNullOrWhiteSpace(p.Value)), StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyDictionary<string, string> ColumnsByField => _columnsByField;

    public string? this[string field] => _columnsByField.GetValueOrDefault(field);

    public static ColumnMapping Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ColumnMapping(new Dictionary<string, string>());
        }

        try
        {
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
            return new ColumnMapping(map);
        }
        catch (JsonException ex)
        {
            throw new LogSourceException(SourceErrorCategory.Configuration, $"The column mapping could not be read: {ex.Message}");
        }
    }

    public string Serialize() =>
        JsonSerializer.Serialize(_columnsByField.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value));

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (this[Timestamp] is null)
        {
            errors.Add("Map a timestamp column: results are ordered and time-filtered by it.");
        }

        if (this[Body] is null)
        {
            errors.Add("Map a message column.");
        }

        var duplicates = _columnsByField.GroupBy(p => p.Value, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 &&
            !g.All(p => p.Key is TraceId or CorrelationId or SpanId)).Select(g => g.Key).ToList();
        if (duplicates.Count > 0)
        {
            errors.Add($"Column(s) mapped to more than one field: {string.Join(", ", duplicates)}.");
        }

        return errors;
    }

    /// <summary>Suggests a mapping target for each column from its name and type (FR-020 "may suggest").</summary>
    public static IReadOnlyList<DiscoveredColumn> Suggest(IReadOnlyList<(string Name, string DataType)> columns)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<DiscoveredColumn>();
        foreach (var (name, type) in columns)
        {
            var suggestion = FieldAliases.Suggest(name) switch
            {
                "Timestamp" when IsDate(type) || IsText(type) => Timestamp,
                "SeverityText" => Severity,
                "Body" => Body,
                "Exception" => Exception,
                { } other when Targets.Any(t => t.Field == other) => other,
                _ => null,
            };

            if (suggestion is null && IdNames.Contains(name, StringComparer.OrdinalIgnoreCase) && OrderableIdTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
            {
                suggestion = RecordId;
            }

            if (suggestion is null && IsDate(type) && TimestampNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                suggestion = Timestamp;
            }

            if (suggestion is not null && !used.Add(suggestion))
            {
                suggestion = null;
            }

            result.Add(new DiscoveredColumn(name, type, suggestion));
        }

        // No timestamp-like name: fall back to the first date column.
        if (!used.Contains(Timestamp) && result.FirstOrDefault(c => c.SuggestedField is null && IsDate(c.DataType)) is { } firstDate)
        {
            result[result.IndexOf(firstDate)] = firstDate with { SuggestedField = Timestamp };
        }

        return result;
    }

    private static bool IsDate(string type) => DateTypes.Contains(type, StringComparer.OrdinalIgnoreCase);

    private static bool IsText(string type) =>
        type.Contains("char", StringComparison.OrdinalIgnoreCase) || type.Contains("text", StringComparison.OrdinalIgnoreCase);
}
