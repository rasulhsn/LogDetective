namespace LogDetective.Domain.Queries;

/// <summary>
/// How a query is executed against one source: which conditions the source executes and which are
/// applied locally. Shown to the user so execution is always transparent (FR-065, section 12.4).
/// </summary>
public sealed record QueryPlan
{
    public required string SourceId { get; init; }

    public required QueryExecutionMode Mode { get; init; }

    public required QuerySupport Support { get; init; }

    /// <summary>Human-readable conditions executed by the source.</summary>
    public IReadOnlyList<string> RemoteConditions { get; init; } = [];

    /// <summary>Human-readable conditions executed on this machine after retrieval.</summary>
    public IReadOnlyList<string> LocalConditions { get; init; } = [];

    /// <summary>Reasons why the query cannot be executed correctly. Non-empty only when unsupported.</summary>
    public IReadOnlyList<string> UnsupportedReasons { get; init; } = [];

    /// <summary>Notes such as performance implications of local post-filtering.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public bool RequiresLocalPostFiltering => LocalConditions.Count > 0;
}

public enum QueryExecutionMode
{
    Local = 0,
    Remote = 1,
    Hybrid = 2,
}

public enum QuerySupport
{
    FullySupported = 0,
    PartiallySupported = 1,
    Unsupported = 2,
}
