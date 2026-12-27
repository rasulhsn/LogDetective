using LogDetective.Domain.Logs;

namespace LogDetective.Domain.Queries;

/// <summary>
/// Source-independent query. Immutable: it is never changed while a query executes.
/// Each connector translates the parts it supports into its native query language.
/// </summary>
public sealed record LogQuery
{
    public DateTimeOffset? From { get; init; }

    public DateTimeOffset? To { get; init; }

    /// <summary>Structured filters, combined with AND.</summary>
    public IReadOnlyCollection<LogFilter> Filters { get; init; } = [];

    public IReadOnlyCollection<LogSort> Sorting { get; init; } = [];

    /// <summary>Free text searched in the body, exception and text fields.</summary>
    public string? SearchText { get; init; }

    public SearchMode SearchMode { get; init; } = SearchMode.Text;

    public bool CaseSensitive { get; init; }

    /// <summary>
    /// The text must be searched as a substring. Sources that search whole words then return their records unfiltered
    /// and the text is checked locally, so nothing is missed.
    /// </summary>
    public bool RequiresSubstringSearch { get; init; }

    /// <summary>Severities to include. Empty means all severities.</summary>
    public IReadOnlySet<LogSeverity> Severities { get; init; } = new HashSet<LogSeverity>();

    /// <summary>
    /// Identifier matched exactly against TraceId, CorrelationId and SpanId (FR-066..068).
    /// </summary>
    public string? CorrelationValue { get; init; }

    /// <summary>Native, source-specific query (LogQL, Query DSL, SQL). Never portable across providers.</summary>
    public string? NativeQuery { get; init; }

    /// <summary>
    /// Conditions that are checked on this machine for every record the connector returns. A local connector may use them to
    /// leave out records that certainly do not meet them. It can also ignore them.
    /// </summary>
    public LogQuery? Hints { get; init; }

    public int PageSize { get; init; } = 500;

    public string? Cursor { get; init; }

    /// <summary>Upper bound of records returned across all sources. Keeps memory bounded.</summary>
    public int MaxResults { get; init; } = 100_000;

    public TimeSpan? Timeout { get; init; }

    /// <summary>When true, only records whose parsing failed are returned.</summary>
    public bool OnlyMalformed { get; init; }

    public bool HasTimeRange => From is not null || To is not null;
}

public enum SearchMode
{
    Text = 0,
    Regex = 1,
}
