namespace LogDetective.Domain.Parsing;

public enum ParserProfileKind
{
    /// <summary>A regular expression with named groups.</summary>
    Regex = 0,

    /// <summary>One JSON object per line, read with JSON paths.</summary>
    Json = 1,

    /// <summary>XML elements, one record per element.</summary>
    Xml = 2,
}

/// <summary>
/// A reusable description of a log format (FR-012, FR-015). Data, not code: new formats need no recompilation.
/// </summary>
public sealed record ParserProfile
{
    public const string SettingPrefix = "profile:";

    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? Description { get; init; }

    public ParserProfileKind Kind { get; init; }

    /// <summary>Regex profiles: the pattern applied to a whole record.</summary>
    public string? Pattern { get; init; }

    /// <summary>
    /// Optional regex for the first line of a multi-line record. Without it a line starts a record when
    /// <see cref="Pattern"/> matches it.
    /// </summary>
    public string? RecordStartPattern { get; init; }

    /// <summary>XML profiles: local name of the element that holds one record.</summary>
    public string? RecordElement { get; init; }

    /// <summary>Which extracted values become which fields. Values without a mapping are kept as attributes.</summary>
    public IReadOnlyList<ParserFieldMapping> Fields { get; init; } = [];

    /// <summary>Custom .NET date formats, tried before the built-in ones.</summary>
    public IReadOnlyList<string> TimestampFormats { get; init; } = [];

    /// <summary>Maps the source's level text to a severity name, for example "E" to "Error".</summary>
    public IReadOnlyDictionary<string, string> LevelMap { get; init; } = new Dictionary<string, string>();

    /// <summary>Value of the file source's "parser" setting that selects this profile.</summary>
    public string SettingValue => SettingPrefix + Id;
}

/// <param name="Source">A regex group name, a JSON path or an XML path (<c>System/Level</c>, <c>@level</c>).</param>
/// <param name="Target">A normalized field such as <c>timestamp</c> or <c>service</c>, or any attribute name.</param>
public sealed record ParserFieldMapping(string Source, string Target);
