using LogDetective.Domain.Logs;

namespace LogDetective.Domain.Correlation;

/// <summary>How a record was related to the investigated identifier, from strongest to weakest.</summary>
public enum CorrelationMatchKind
{
    ExactTraceId = 0,
    ExactCorrelationId = 1,
    ExactSpanId = 2,
    ConfiguredMapping = 3,

    /// <summary>Time/service proximity only. Never a confirmed relationship (FR-071).</summary>
    Heuristic = 4,
}

public sealed record CorrelationMatch(LogEntry Entry, CorrelationMatchKind Kind, string MatchedField)
{
    public bool IsConfirmed => Kind != CorrelationMatchKind.Heuristic;
}
