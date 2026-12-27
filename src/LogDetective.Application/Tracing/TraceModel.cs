using LogDetective.Domain.Logs;

namespace LogDetective.Application.Tracing;

/// <summary>Where the position and length of a span come from. Shown to the user, because they differ in meaning.</summary>
public enum TimingSource
{
    /// <summary>The logs contain the start and the end.</summary>
    Measured = 0,

    /// <summary>The logs contain the duration; the record is assumed to be written at the end.</summary>
    Reported = 1,

    /// <summary>Only the first and last record are known. The real operation can be longer.</summary>
    Observed = 2,
}

/// <summary>One operation of a trace.</summary>
public sealed class TraceSpan
{
    public required string Id { get; init; }

    public string? ParentId { get; init; }

    public required string Name { get; init; }

    public required string Service { get; init; }

    public required DateTimeOffset Start { get; init; }

    public required DateTimeOffset End { get; init; }

    public required TimingSource Timing { get; init; }

    public required IReadOnlyList<LogEntry> Entries { get; init; }

    public bool HasError { get; init; }

    /// <summary>The span names a parent that is not in the loaded records.</summary>
    public bool IsParentMissing { get; init; }

    /// <summary>True for a row that groups records of a service because they carry no span ID.</summary>
    public bool IsGroup { get; init; }

    public int Depth { get; internal set; }

    public IReadOnlyList<TraceSpan> Children { get; internal set; } = [];

    /// <summary>Time in which none of the children was running. Null unless the durations are known.</summary>
    public TimeSpan? SelfTime { get; internal set; }

    /// <summary>The span lies on the chain of operations that determined the total duration.</summary>
    public bool IsCritical { get; internal set; }

    /// <summary>The span with the largest share of the critical path.</summary>
    public bool IsBottleneck { get; internal set; }

    public TimeSpan Duration => End - Start;

    public bool IsDurationKnown => Timing != TimingSource.Observed;
}

/// <param name="Rows">Every span, parents before their children, siblings in time order.</param>
/// <param name="Warnings">Facts that make the picture incomplete.</param>
public sealed record TraceView(IReadOnlyList<TraceSpan> Rows, DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<string> Warnings)
{
    public TimeSpan Duration => End - Start;

    public static readonly TraceView Empty = new([], default, default, []);
}
