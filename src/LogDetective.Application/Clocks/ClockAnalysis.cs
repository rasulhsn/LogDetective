using LogDetective.Application.Fields;
using LogDetective.Application.Relationships;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Clocks;

/// <summary>How well a statement about a clock is supported. The criteria are in <see cref="ClockAnalysisOptions"/>.</summary>
public enum ClockEvidence
{
    Insufficient = 0,
    Weak = 1,
    Moderate = 2,
    Strong = 3,
}

/// <summary>What a pair of records says about two clocks.</summary>
public enum ClockRelation
{
    /// <summary>Cause and effect only. Shows on which side an offset cannot be.</summary>
    OneWay = 0,

    /// <summary>An operation inside another one. The caller probably waited, but the logs do not say so.</summary>
    Nested = 1,

    /// <summary>A request and its response. The offset lies between two limits.</summary>
    RoundTrip = 2,
}

/// <summary>An order of events that the timestamps contradict.</summary>
public enum ClockContradiction
{
    ChildBeforeParent = 0,
    ResponseBeforeRequest = 1,
    ConsumerBeforeProducer = 2,
    EffectBeforeCause = 3,
}

/// <summary>
/// One pair of related records of two clocks. The limits are for the offset of <see cref="To"/> minus the offset of
/// <see cref="From"/>; a positive offset means that a clock is ahead.
/// </summary>
/// <param name="Basis">The relationship, for the user.</param>
/// <param name="Contradiction">Set when the pair is impossible with equal clocks.</param>
public sealed record ClockSample(
    string From, string To, DateTimeOffset Time, TimeSpan? Lower, TimeSpan? Upper, ClockRelation Relation, string Basis,
    LogEntry Cause, LogEntry Effect, string TransactionId, ClockContradiction? Contradiction = null)
{
    /// <summary>True when <see cref="From"/> is the clock of the effect.</summary>
    public bool IsReversed { get; private init; }

    /// <summary>The same statement seen from the other clock.</summary>
    public ClockSample Reversed() => this with { From = To, To = From, Lower = -Upper, Upper = -Lower, IsReversed = !IsReversed };
}

public enum ClockModel
{
    Constant = 0,
    Drift = 1,
    Step = 2,
}

/// <summary>One point of the offset chart.</summary>
public sealed record ClockPoint(DateTimeOffset Time, TimeSpan Offset, bool IsRejected);

/// <summary>The offset between two clocks that have related records.</summary>
public sealed record ClockPair
{
    public required string From { get; init; }

    public required string To { get; init; }

    /// <summary>The most plausible offset. Null when the records only limit it.</summary>
    public TimeSpan? Estimate { get; init; }

    /// <summary>Every offset below this contradicts the records. Null when there is no such limit.</summary>
    public TimeSpan? Lower { get; init; }

    public TimeSpan? Upper { get; init; }

    public ClockModel Model { get; init; }

    /// <summary>Change of the offset per hour, for a drift.</summary>
    public TimeSpan DriftPerHour { get; init; }

    /// <summary>Size and moment of a sudden change.</summary>
    public TimeSpan Step { get; init; }

    public DateTimeOffset? StepAt { get; init; }

    /// <summary>Samples that were used, without the rejected ones.</summary>
    public int Samples { get; init; }

    public int RoundTrips { get; init; }

    public int Rejected { get; init; }

    public ClockEvidence Evidence { get; init; }

    /// <summary>The limits rule out equal clocks.</summary>
    public bool IsOffsetCertain { get; init; }

    public IReadOnlyList<ClockPoint> Points { get; init; } = [];

    public IReadOnlyList<ClockSample> Evidences { get; init; } = [];

    public string Calculation { get; init; } = string.Empty;

    public ClockPair Reversed() => this with
    {
        From = To, To = From, Estimate = -Estimate, Lower = -Upper, Upper = -Lower, DriftPerHour = -DriftPerHour, Step = -Step,
        Points = Points.Select(p => p with { Offset = -p.Offset }).ToList(), Evidences = Evidences.Select(s => s.Reversed()).ToList(),
    };
}

/// <summary>How the timestamps of one clock are written.</summary>
public enum ZoneUse
{
    /// <summary>The original text is not available, or contains no recognizable timestamp.</summary>
    Unknown = 0,
    Stated = 1,
    Missing = 2,
    Mixed = 3,
}

/// <summary>What the records of one clock show without comparing them with others.</summary>
public sealed record ClockFacts
{
    public required string Origin { get; init; }

    public int Records { get; init; }

    public int WithoutTimestamp { get; init; }

    /// <summary>Records whose text contains something that looks like a timestamp although none was read.</summary>
    public int UnreadTimestamps { get; init; }

    public ZoneUse Zone { get; init; }

    /// <summary>The smallest unit that the timestamps use. Null when too few records have a timestamp.</summary>
    public TimeSpan? Precision { get; init; }

    public IReadOnlyList<string> Hosts { get; init; } = [];

    public IReadOnlyList<string> Sources { get; init; } = [];

    /// <summary>Records that are older than the record before them in the same file.</summary>
    public int OutOfOrder { get; init; }

    public TimeSpan LargestDisorder { get; init; }

    /// <summary>The largest jump back after which the file went on in the past.</summary>
    public TimeSpan? JumpBack { get; init; }

    public DateTimeOffset? JumpBackAt { get; init; }

    public int NegativeDurations { get; init; }

    public int Delayed { get; init; }

    public TimeSpan LargestDelay { get; init; }

    public IReadOnlyDictionary<ClockIssueKind, IReadOnlyList<LogEntry>> Examples { get; init; } = new Dictionary<ClockIssueKind, IReadOnlyList<LogEntry>>();
}

public enum ClockIssueKind
{
    Offset = 0,
    Drift = 1,
    SuddenChange = 2,
    TimeZone = 3,
    MissingTimeZone = 4,
    Precision = 5,
    UnreadableTimestamps = 6,
    OutOfOrder = 7,
    DelayedIngestion = 8,
    NegativeDuration = 9,
    InsufficientEvidence = 10,
    NotComparable = 11,
}

/// <summary>A possible problem with a clock or with timestamps. Never a proven cause.</summary>
public sealed record ClockFinding
{
    public required ClockIssueKind Kind { get; init; }

    public required string Origin { get; init; }

    public string? Reference { get; init; }

    public required string Title { get; init; }

    public required string Explanation { get; init; }

    public TimeSpan? Estimate { get; init; }

    public TimeSpan? Lower { get; init; }

    public TimeSpan? Upper { get; init; }

    public int Samples { get; init; }

    public int Rejected { get; init; }

    public ClockEvidence Evidence { get; init; }

    public IReadOnlyList<string> Limitations { get; init; } = [];

    public IReadOnlyList<string> NextSteps { get; init; } = [];

    /// <summary>Original records behind the finding, limited to <see cref="ClockAnalysisOptions.MaxEvidence"/>.</summary>
    public IReadOnlyList<LogEntry> Records { get; init; } = [];

    public string Range => Lower is null && Upper is null ? string.Empty : Describe(Lower, Upper);

    public static string Describe(TimeSpan? lower, TimeSpan? upper) => (lower, upper) switch
    {
        ({ } l, { } u) => $"{DurationText.HumanizeSigned(l)} to {DurationText.HumanizeSigned(u)}",
        (null, { } u) => $"at most {DurationText.HumanizeSigned(u)}",
        ({ } l, null) => $"at least {DurationText.HumanizeSigned(l)}",
        _ => "not known",
    };

    /// <summary>True for a problem of the clock itself, false for a problem of how time is written or delivered.</summary>
    public bool IsClockIssue => Kind is ClockIssueKind.Offset or ClockIssueKind.Drift or ClockIssueKind.SuddenChange or ClockIssueKind.TimeZone;
}

/// <summary>One clock and its offset from the reference of its group.</summary>
public sealed record ClockResult
{
    public required string Origin { get; init; }

    /// <summary>Clocks in different groups have no related records and cannot be compared.</summary>
    public required int Group { get; init; }

    public required string Reference { get; init; }

    public bool IsReference => Origin == Reference;

    public TimeSpan? Estimate { get; init; }

    public TimeSpan? Lower { get; init; }

    public TimeSpan? Upper { get; init; }

    public bool IsOffsetCertain { get; init; }

    public int Samples { get; init; }

    public int Rejected { get; init; }

    public ClockEvidence Evidence { get; init; }

    /// <summary>The comparisons that lead from the reference to this clock.</summary>
    public IReadOnlyList<ClockPair> Path { get; init; } = [];

    /// <summary>The possible offsets in words, such as <c>+2.39 s to +2.41 s</c>.</summary>
    public string Range => IsReference ? string.Empty : ClockFinding.Describe(Lower, Upper);

    /// <summary>What would have to be added to the timestamps. Null when nothing defensible can be suggested.</summary>
    public TimeSpan? SuggestedCorrection { get; init; }

    public int AffectedTransactions { get; init; }

    public required ClockFacts Facts { get; init; }
}

/// <summary>The result of a clock analysis. It always describes original timestamps, whatever corrections are in use.</summary>
public sealed record ClockAnalysis(
    IReadOnlyList<ClockResult> Clocks, IReadOnlyList<ClockPair> Pairs, IReadOnlyList<ClockFinding> Findings, IReadOnlyList<Transaction> Transactions, int AffectedTransactions,
    IReadOnlyDictionary<ClockContradiction, int> Contradictions, IReadOnlyList<string> Notes)
{
    public static readonly ClockAnalysis Empty = new([], [], [], [], 0, new Dictionary<ClockContradiction, int>(), []);

    /// <summary>The largest offset with at least moderate evidence.</summary>
    public ClockResult? Largest => Clocks.Where(c => c is { IsOffsetCertain: true, Estimate: not null, Evidence: >= ClockEvidence.Moderate }).MaxBy(c => c.Estimate!.Value.Duration());
}
