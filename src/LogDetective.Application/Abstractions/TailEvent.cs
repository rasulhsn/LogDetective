using LogDetective.Domain.Logs;

namespace LogDetective.Application.Abstractions;

/// <summary>An item produced by a live tail session.</summary>
public abstract record TailEvent;

public sealed record TailRecord(LogEntry Entry) : TailEvent;

/// <summary>A notice about the tail session itself (rotation, truncation, file missing). Not log data.</summary>
public sealed record TailNotice(string SourceId, string Message, TailNoticeKind Kind) : TailEvent;

public enum TailNoticeKind
{
    Info = 0,
    Truncated = 1,
    Rotated = 2,
    FileMissing = 3,

    /// <summary>Records written during this time may be missing.</summary>
    Gap = 4,

    /// <summary>Records after this notice may have been shown before.</summary>
    PossibleDuplicate = 5,

    /// <summary>It is not certain that everything was seen.</summary>
    Uncertain = 6,

    Reconnecting = 7,

    /// <summary>The connection is back and nothing was missed.</summary>
    Reconnected = 8,

    /// <summary>This input is not followed any more; others of the same source are.</summary>
    Stopped = 9,
}
