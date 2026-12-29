using LogDetective.Application.Fields;
using LogDetective.Application.Tracing;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Visualization;

/// <summary>What the height of a cell shows.</summary>
public sealed record TimelineMetric(string Id, string Name, Func<TimelineCell, double> Read)
{
    public static readonly IReadOnlyList<TimelineMetric> All =
    [
        new("count", "Records", c => c.Count),
        new("errors", "Errors", c => c.Errors),
        new("error-rate", "Share of errors", c => c.Count == 0 ? 0 : (double)c.Errors / c.Count),
        new("duration", "Average reported duration (ms)", c => c.Timed == 0 ? 0 : c.TotalDuration.TotalMilliseconds / c.Timed),
    ];

    public static TimelineMetric Find(string? id) => All.FirstOrDefault(m => m.Id == id) ?? All[0];
}

/// <summary>What the rows of the timeline are.</summary>
public sealed record TimelineLane(string Id, string Name, Func<LogEntry, string?> Read)
{
    public static readonly IReadOnlyList<TimelineLane> All =
    [
        new("service", "Services", e => e.ServiceName),
        new("source", "Sources", e => e.SourceId),
        new("level", "Levels", e => e.Severity.ToString()),
        new("host", "Hosts", e => e.HostName),
    ];

    public static TimelineLane Find(string? id) => All.FirstOrDefault(l => l.Id == id) ?? All[0];
}

public readonly record struct TimelineCell(int Count, int Errors, int Timed, TimeSpan TotalDuration);

/// <summary>Records counted per interval and lane. Its size depends on the number of cells, not on the number of records.</summary>
/// <param name="Cells">First index: lane; second index: interval.</param>
public sealed record EventTimeline(
    IReadOnlyList<string> Lanes, DateTimeOffset Start, TimeSpan Interval, TimelineCell[][] Cells, int WithoutTimestamp, int HiddenLanes)
{
    public static readonly EventTimeline Empty = new([], default, TimeSpan.FromSeconds(1), [], 0, 0);

    public int Intervals => Cells.Length == 0 ? 0 : Cells[0].Length;

    public DateTimeOffset End => Start + (Interval * Intervals);

    public DateTimeOffset TimeAt(int interval) => Start + (Interval * interval);

    /// <summary>Sum over every lane, for density displays.</summary>
    public IReadOnlyList<TimelineCell> Totals => Enumerable.Range(0, Intervals)
        .Select(i => Cells.Aggregate(default(TimelineCell), (sum, lane) => new TimelineCell(sum.Count + lane[i].Count, sum.Errors + lane[i].Errors, sum.Timed + lane[i].Timed, sum.TotalDuration + lane[i].TotalDuration)))
        .ToList();
}

public static class EventTimelineBuilder
{
    public const string Unknown = "(unknown)";

    /// <param name="intervals">Number of intervals to aim for.</param>
    /// <param name="maxLanes">The busiest lanes that are kept; the others are counted in <see cref="EventTimeline.HiddenLanes"/>.</param>
    /// <param name="clock">Decides at which time a record is counted; original timestamps when it is left out.</param>
    public static EventTimeline Build(IReadOnlyCollection<LogEntry> entries, TimelineLane lane, int intervals, int maxLanes, DateTimeOffset? from = null, DateTimeOffset? to = null, RecordClock? clock = null)
    {
        clock ??= RecordClock.Original;
        var dated = entries.Select(e => (Entry: e, Time: clock.TimeOf(e))).Where(e => e.Time is { } t && (from is null || t >= from) && (to is null || t <= to))
            .Select(e => (e.Entry, Time: e.Time!.Value)).ToList();
        var without = entries.Count(e => e.Timestamp is null);
        if (dated.Count == 0)
        {
            return EventTimeline.Empty with { WithoutTimestamp = without };
        }

        var start = from ?? dated.Min(e => e.Time);
        var end = to ?? dated.Max(e => e.Time);
        var interval = TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerMillisecond, ((end - start).Ticks / Math.Max(1, intervals)) + 1));
        var count = (int)((end - start).Ticks / interval.Ticks) + 1;
        var groups = dated.GroupBy(e => lane.Read(e.Entry) ?? Unknown, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ToList();
        var kept = groups.Take(maxLanes).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var cells = kept.Select(g =>
        {
            var row = new TimelineCell[count];
            foreach (var (entry, time) in g)
            {
                ref var cell = ref row[(int)((time - start).Ticks / interval.Ticks)];
                var timing = SpanTiming.TryRead(entry);
                cell = new TimelineCell(cell.Count + 1, cell.Errors + (TraceBuilder.IsError(entry) ? 1 : 0),
                    cell.Timed + (timing is null ? 0 : 1), cell.TotalDuration + (timing?.Duration ?? TimeSpan.Zero));
            }

            return row;
        }).ToArray();
        return new EventTimeline(kept.Select(g => g.Key).ToList(), start, interval, cells, without, groups.Count - kept.Count);
    }
}
