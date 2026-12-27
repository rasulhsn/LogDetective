using LogDetective.Domain.Detection;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Detection;

/// <summary>What a finding rests on. Shown with every finding, so an interpretation is never read as a fact.</summary>
public enum FindingBasis
{
    /// <summary>The records say so directly.</summary>
    Observed = 0,

    /// <summary>A number differs clearly from the others. That can have harmless reasons.</summary>
    Statistical = 1,

    /// <summary>An explanation that fits the records. It is not proven.</summary>
    SuspectedCause = 2,
}

public sealed record Finding(string Title, string Description, FindingSeverity Severity, FindingBasis Basis)
{
    public string DetectorId { get; init; } = string.Empty;

    public string DetectorName { get; init; } = string.Empty;

    public string? Service { get; init; }

    public DateTimeOffset? Start { get; init; }

    public DateTimeOffset? End { get; init; }

    /// <summary>Some of the records behind the finding.</summary>
    public IReadOnlyList<LogEntry> Evidence { get; init; } = [];

    /// <summary>How many records there are in all.</summary>
    public long EvidenceCount { get; init; }

    /// <summary>Keeps the first records as evidence and derives the period from all of them.</summary>
    public Finding WithEvidence(IReadOnlyCollection<LogEntry> records, int limit = 50) => this with
    {
        Evidence = records.Take(limit).ToList(),
        EvidenceCount = records.Count,
        Start = Start ?? records.Min(r => r.Timestamp),
        End = End ?? records.Max(r => r.Timestamp),
    };
}
