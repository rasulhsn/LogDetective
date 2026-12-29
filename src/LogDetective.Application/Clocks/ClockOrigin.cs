using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;

namespace LogDetective.Application.Clocks;

/// <summary>Names the clock that wrote a record.</summary>
internal sealed class ClockOrigin(ClockGrouping grouping, IReadOnlyDictionary<string, string> sourceNames)
{
    public string Of(LogEntry entry) => grouping switch
    {
        ClockGrouping.Host => entry.HostName ?? entry.ServiceName ?? SourceOf(entry),
        ClockGrouping.Source => SourceOf(entry),
        _ => entry.ServiceName ?? SourceOf(entry),
    };

    public string SourceOf(LogEntry entry) => sourceNames.GetValueOrDefault(entry.SourceId, entry.SourceId);
}
