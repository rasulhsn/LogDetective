namespace LogDetective.Domain.Sources;

/// <summary>
/// What a connector can execute <b>at the source</b>. Anything not supported here is either
/// executed locally (post-filtering) or reported as unsupported; it is never silently dropped.
/// </summary>
public sealed record LogSourceCapabilities
{
    public bool SupportsLiveTail { get; init; }

    public bool SupportsPagination { get; init; }

    public bool SupportsServerSideFiltering { get; init; }

    public bool SupportsFullTextSearch { get; init; }

    public bool SupportsRegex { get; init; }

    public bool SupportsAggregations { get; init; }

    public bool SupportsFieldDiscovery { get; init; }

    public bool SupportsTimeFiltering { get; init; }

    public bool SupportsSeverityFiltering { get; init; }

    public bool SupportsStableOrdering { get; init; }

    /// <summary>True when the connector reads local data and every filter is executed on this machine.</summary>
    public bool IsLocal { get; init; }

    /// <summary>
    /// Window searched when the query has no start time. Remote sources set it so that "all time" never becomes an
    /// unrestricted scan of a production system (FR-024). Null means the whole source is read.
    /// </summary>
    public TimeSpan? DefaultLookback { get; init; }

    /// <summary>Fields the source can filter on server-side. Empty means none.</summary>
    public IReadOnlySet<string> ServerSideFilterFields { get; init; } = new HashSet<string>();
}
