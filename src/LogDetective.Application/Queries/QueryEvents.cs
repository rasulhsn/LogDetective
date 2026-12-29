using LogDetective.Application.Common;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;

namespace LogDetective.Application.Queries;

/// <summary>Progress of a multi-source query, streamed to the UI.</summary>
public abstract record QueryEvent;

public sealed record SourceStarted(string SourceId, string SourceName, QueryPlan Plan) : QueryEvent;

public sealed record EntriesReceived(string SourceId, IReadOnlyList<LogEntry> Entries) : QueryEvent;

public sealed record SourceCompleted(string SourceId, long RecordCount, long ScannedCount, TimeSpan Duration) : QueryEvent
{
    /// <summary>Why records of this source may be missing although it was read without an error. Empty when all of it was read.</summary>
    public IReadOnlyList<string> PartialReasons { get; init; } = [];
}

public sealed record SourceFailed(
    string SourceId,
    string SourceName,
    SourceErrorCategory Category,
    string Message,
    bool IsRetryable,
    long RecordsReceived,
    string SuggestedAction) : QueryEvent;

public sealed record SourceCancelled(string SourceId, long RecordsReceived) : QueryEvent;

public sealed record QueryCompleted(long TotalRecords, bool LimitReached, bool Cancelled, int FailedSources, TimeSpan Duration) : QueryEvent
{
    /// <summary>Texts that a regular expression could not finish checking in time; they were treated as not matching.</summary>
    public long RegexTimeouts { get; init; }

    /// <summary>Sources of which only a part was read, for example the end of large files on a server.</summary>
    public int PartialSources { get; init; }

    /// <summary>True when the result may not contain every matching record.</summary>
    public bool IsPartial => LimitReached || Cancelled || FailedSources > 0 || RegexTimeouts > 0 || PartialSources > 0;
}

public sealed record QueryExecutionOptions
{
    /// <summary>Maximum number of sources queried at the same time (section 19.5).</summary>
    public int MaxConcurrentSources { get; init; } = 4;

    /// <summary>Records per UI batch.</summary>
    public int BatchSize { get; init; } = 500;

    /// <summary>Longest time a partially filled batch is held before being flushed.</summary>
    public TimeSpan BatchInterval { get; init; } = TimeSpan.FromMilliseconds(150);

    /// <summary>Capacity of the bounded result channel, in batches.</summary>
    public int ChannelCapacity { get; init; } = 32;
}
