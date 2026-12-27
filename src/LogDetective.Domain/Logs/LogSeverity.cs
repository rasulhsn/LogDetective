namespace LogDetective.Domain.Logs;

/// <summary>Normalized severity buckets. The original text is always kept in <see cref="LogEntry.SeverityText"/>.</summary>
public enum LogSeverity
{
    Unknown = 0,
    Trace = 1,
    Debug = 2,
    Information = 3,
    Warning = 4,
    Error = 5,
    Critical = 6,
}
