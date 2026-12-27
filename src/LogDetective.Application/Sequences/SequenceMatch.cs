using LogDetective.Domain.Logs;

namespace LogDetective.Application.Sequences;

public enum SequenceOutcome
{
    /// <summary>Every required event was observed in time.</summary>
    Complete = 0,

    /// <summary>A required event was not observed in the searched records.</summary>
    Incomplete,

    /// <summary>Every required event was observed, but one came too late.</summary>
    Timeout,

    /// <summary>Undecided: the searched period ends before the time limit, or may have started too late.</summary>
    Open,

    OutOfOrder,

    Duplicate,

    /// <summary>A forbidden or unexpected event was observed.</summary>
    Violated,
}

public enum SequenceIssueKind
{
    Missing = 0,
    TooLate,
    OutOfOrder,
    Duplicate,
    Forbidden,
    Unexpected,
    PeriodBoundary,
}

public sealed record SequenceIssue(SequenceIssueKind Kind, string? Step, string Message);

/// <summary>A record that matched a step. <paramref name="Entry"/> is the evidence.</summary>
public sealed record SequenceEvent(DateTimeOffset Timestamp, LogEntry Entry);

public sealed record StepObservation(string Name, EventRole Role, IReadOnlyList<SequenceEvent> Events, bool IsMissing);

/// <summary>One observed sequence. "Missing" always means "not observed in the records that were searched".</summary>
public sealed record SequenceMatch
{
    public required IReadOnlyList<object?> Key { get; init; }

    public required SequenceOutcome Outcome { get; init; }

    public required IReadOnlyList<StepObservation> Steps { get; init; }

    public required IReadOnlyList<SequenceIssue> Issues { get; init; }

    public required IReadOnlyList<string> Missing { get; init; }

    /// <summary>The last observed step and the first one that is missing after it, such as "Paid → Shipped".</summary>
    public string? BrokenTransition { get; init; }

    public required DateTimeOffset Start { get; init; }

    public required DateTimeOffset End { get; init; }

    public TimeSpan Duration => End - Start;

    public bool Has(SequenceIssueKind kind) => Issues.Any(i => i.Kind == kind);

    public SequenceMatch WithEntries(Func<LogEntry, LogEntry> change) => this with
    {
        Steps = Steps.Select(s => s with { Events = s.Events.Select(e => e with { Entry = change(e.Entry) }).ToList() }).ToList(),
    };
}
