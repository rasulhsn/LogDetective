using LogDetective.Domain.Logs;

namespace LogDetective.Domain.Errors;

/// <summary>Snapshot of a group of records that share an error fingerprint (section 17.3).</summary>
public sealed record ErrorGroup
{
    public required string Fingerprint { get; init; }

    public required string DisplayName { get; init; }

    public string? ExceptionType { get; init; }

    public long Count { get; init; }

    public DateTimeOffset? FirstSeen { get; init; }

    public DateTimeOffset? LastSeen { get; init; }

    public IReadOnlyCollection<string> AffectedServices { get; init; } = [];

    public IReadOnlyCollection<string> AffectedHosts { get; init; } = [];

    public IReadOnlyCollection<string> RelatedCorrelationIds { get; init; } = [];

    /// <summary>A bounded number of example records.</summary>
    public IReadOnlyList<LogEntry> Examples { get; init; } = [];

    /// <summary>Occurrences per time bucket (bucket start, count), ordered by time.</summary>
    public IReadOnlyList<KeyValuePair<DateTimeOffset, long>> Trend { get; init; } = [];
}
