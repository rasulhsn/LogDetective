namespace LogDetective.Application.Ldql.Execution;

/// <summary>Bounds that keep a query from using unlimited time or memory. Reaching one makes the result incomplete.</summary>
public sealed record LdqlLimits
{
    /// <summary>Records read from all sources after pre-filtering.</summary>
    public int MaxRecords { get; init; } = 10_000_000;

    public int MaxRows { get; init; } = 100_000;

    /// <summary>Distinct groups of GROUP BY, CORRELATE BY and SEQUENCE BY.</summary>
    public int MaxGroups { get; init; } = 200_000;

    /// <summary>Records or events held in memory by sorting, correlation and sequences.</summary>
    public int MaxBuffered { get; init; } = 1_000_000;

    public TimeSpan? Timeout { get; init; } = TimeSpan.FromMinutes(5);
}
