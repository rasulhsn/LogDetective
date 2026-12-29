using LogDetective.Application.Fields;
using LogDetective.Application.Tracing;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Visualization;

/// <summary>What was observed of a service up to a moment. It describes records, not the health of the service.</summary>
/// <param name="Records">Records in the recent period.</param>
/// <param name="Errors">Errors in the recent period.</param>
public sealed record ServiceActivity(string Service, int Records, int Errors, DateTimeOffset? LastSeen, LogEntry? LastError);

/// <summary>A notable moment on the replay axis.</summary>
public sealed record IncidentMarker(DateTimeOffset Time, string Text, int Errors);

/// <summary>
/// Replays recorded events in time order. It holds positions in a sorted list and never creates an event: between two
/// records nothing happens.
/// </summary>
public sealed class ReplaySession
{
    private readonly LogEntry[] _entries;
    private readonly DateTimeOffset[] _times;
    private readonly RecordClock _clock;

    /// <param name="clock">Decides at which time a record is replayed; original timestamps when it is left out.</param>
    public ReplaySession(IEnumerable<LogEntry> entries, RecordClock? clock = null)
    {
        _clock = clock ?? RecordClock.Original;
        var all = entries as IReadOnlyCollection<LogEntry> ?? entries.ToList();
        _entries = all.Where(e => e.Timestamp is not null).OrderBy(e => _clock.TimeOf(e)).ThenBy(e => e.SourceId, StringComparer.Ordinal).ThenBy(e => e.RecordId, StringComparer.Ordinal).ToArray();
        _times = _entries.Select(e => _clock.TimeOf(e)!.Value).ToArray();
        WithoutTimestamp = all.Count - _entries.Length;
        Services = _entries.Select(ServiceOf).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (_times.Length > 0)
        {
            Position = Start;
        }
    }

    public int Count => _entries.Length;

    /// <summary>Records that cannot be replayed because their time is unknown.</summary>
    public int WithoutTimestamp { get; }

    public IReadOnlyList<string> Services { get; }

    public DateTimeOffset Start => _times.Length == 0 ? default : _times[0];

    public DateTimeOffset End => _times.Length == 0 ? default : _times[^1];

    public DateTimeOffset Position { get; private set; }

    /// <summary>Records up to and including the position.</summary>
    public int Played => UpperBound(Position);

    public bool IsAtEnd => Position >= End;

    /// <summary>The last record at or before the position.</summary>
    public LogEntry? Current => Played is > 0 and var n ? _entries[n - 1] : null;

    public void Seek(DateTimeOffset time) => Position = time < Start ? Start : time > End ? End : time;

    /// <summary>Moves forward and returns the records that were passed.</summary>
    public IReadOnlyList<LogEntry> Advance(TimeSpan by)
    {
        var from = Played;
        Seek(Position + by);
        return _entries[from..Math.Max(from, Played)];
    }

    /// <summary>Moves to the next record with a later time.</summary>
    public LogEntry? Next(Func<LogEntry, bool>? filter = null)
    {
        for (var i = Played; i < _entries.Length; i++)
        {
            if (filter is null || filter(_entries[i]))
            {
                Position = _times[i];
                return _entries[i];
            }
        }

        return null;
    }

    /// <summary>Moves to the closest record with an earlier time.</summary>
    public LogEntry? Previous(Func<LogEntry, bool>? filter = null)
    {
        for (var i = LowerBound(Position) - 1; i >= 0; i--)
        {
            if (filter is null || filter(_entries[i]))
            {
                Position = _times[i];
                return _entries[i];
            }
        }

        return null;
    }

    /// <summary>The records before the position, newest last.</summary>
    public IReadOnlyList<LogEntry> Recent(int count) => _entries[Math.Max(0, Played - count)..Played];

    /// <summary>What each service logged in the period that ends at the position.</summary>
    public IReadOnlyList<ServiceActivity> ActivityWithin(TimeSpan period)
    {
        var played = Played;
        var recent = _entries[LowerBound(Position - period)..played].ToLookup(ServiceOf, StringComparer.OrdinalIgnoreCase);
        return Services.Select(s =>
        {
            var records = recent[s].ToList();
            var errors = records.Where(TraceBuilder.IsError).ToList();
            return new ServiceActivity(s, records.Count, errors.Count, (records.LastOrDefault() is { } last ? _clock.TimeOf(last) : null) ?? LastSeen(s, played), errors.LastOrDefault());
        }).ToList();
    }

    /// <summary>Intervals with clearly more errors than usual, and the first error. Statistics, not a diagnosis.</summary>
    public IReadOnlyList<IncidentMarker> FindIncidents(int intervals = 120)
    {
        if (Count == 0 || Array.Find(_entries, TraceBuilder.IsError) is not { } first)
        {
            return [];
        }

        var timeline = EventTimelineBuilder.Build(_entries, TimelineLane.All[0], intervals, int.MaxValue, clock: _clock);
        var errors = timeline.Totals.Select(c => c.Errors).ToArray();
        var mean = errors.Average();
        var deviation = Math.Sqrt(errors.Average(e => (e - mean) * (e - mean)));
        var limit = Math.Max(3, mean + (3 * deviation));
        var markers = new List<IncidentMarker> { new(_clock.TimeOf(first)!.Value, $"First error: {ServiceOf(first)}", 1) };
        for (var i = 0; i < errors.Length; i++)
        {
            if (errors[i] >= limit && (i == 0 || errors[i - 1] < limit))
            {
                markers.Add(new IncidentMarker(timeline.TimeAt(i), $"{errors[i]} errors (usually {mean:0.#})", errors[i]));
            }
        }

        return markers;
    }

    private DateTimeOffset? LastSeen(string service, int played)
    {
        for (var i = played - 1; i >= 0; i--)
        {
            if (ServiceOf(_entries[i]).Equals(service, StringComparison.OrdinalIgnoreCase))
            {
                return _times[i];
            }
        }

        return null;
    }

    private int UpperBound(DateTimeOffset time)
    {
        int low = 0, high = _times.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            (low, high) = _times[middle] <= time ? (middle + 1, high) : (low, middle);
        }

        return low;
    }

    private int LowerBound(DateTimeOffset time)
    {
        int low = 0, high = _times.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            (low, high) = _times[middle] < time ? (middle + 1, high) : (low, middle);
        }

        return low;
    }

    private static string ServiceOf(LogEntry entry) => entry.ServiceName ?? entry.SourceId;
}
