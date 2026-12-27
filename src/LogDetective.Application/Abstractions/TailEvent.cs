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
}
