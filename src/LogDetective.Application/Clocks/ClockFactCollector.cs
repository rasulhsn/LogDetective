using System.Globalization;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Clocks;

/// <summary>Examines the timestamps of each clock on its own.</summary>
internal sealed class ClockFactCollector(ClockAnalysisOptions options, ClockOrigin origin)
{
    private const int MaxExamples = 50;
    private const int MinimumForPrecision = 10;

    private static readonly TimeSpan[] Units =
        [TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(1), TimeSpan.FromMicroseconds(1), new(1)];

    public IReadOnlyList<ClockFacts> Collect(IReadOnlyCollection<LogEntry> entries, CancellationToken cancellationToken)
    {
        var states = new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var name = origin.Of(entry);
            if (!states.TryGetValue(name, out var state))
            {
                states[name] = state = new State(name);
            }

            Add(state, entry);
            if (state.Records % 4096 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        return states.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(s =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Order(s);
            return Finish(s);
        }).ToList();
    }

    private void Add(State state, LogEntry entry)
    {
        state.Records++;
        state.Sources.Add(origin.SourceOf(entry));
        if (entry.HostName is { } host)
        {
            state.Hosts.Add(host);
        }

        if (state.Examined < options.ExaminedTexts && entry.RawRecord is not null)
        {
            state.Examined++;
            var text = TimestampText.Find(entry);
            if (entry.Timestamp is not null && text is { HasZone: { } hasZone })
            {
                if (hasZone)
                {
                    state.WithZone++;
                }
                else
                {
                    state.WithoutZone++;
                    state.Example(ClockIssueKind.MissingTimeZone, entry);
                }
            }
            else if (entry.Timestamp is null && text is not null)
            {
                state.Unread++;
                state.Example(ClockIssueKind.UnreadableTimestamps, entry);
            }
        }

        if (entry.Attributes.Count > 0 && SpanTiming.IsNegative(entry))
        {
            state.Negative++;
            state.Example(ClockIssueKind.NegativeDuration, entry);
        }

        if (entry.Timestamp is not { } time)
        {
            state.Undated++;
            return;
        }

        state.Refine(time);
        if (entry.Attributes.Count > 0 && SpanTiming.TryRead(entry) is { Start: { } start } timing)
        {
            state.Refine(start);
            state.Refine(start + timing.Duration);
        }

        if (ArrivalOf(entry) is { } arrival && arrival - time > options.IngestionDelay)
        {
            state.Delayed++;
            state.LargestDelay = Max(state.LargestDelay, arrival - time);
            state.Example(ClockIssueKind.DelayedIngestion, entry);
        }

        // The line number tells the order in which the records were written. Not every source has one.
        if (entry.OriginalRecordId is { } id && id.LastIndexOf(':') is >= 0 and var colon &&
            long.TryParse(id.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var line))
        {
            var file = (entry.SourceId, entry.Resource.GetValueOrDefault("log.file.path") as string ?? id[..colon]);
            (state.Files.TryGetValue(file, out var list) ? list : state.Files[file] = []).Add((line, entry));
        }
    }

    private DateTimeOffset? ArrivalOf(LogEntry entry)
    {
        foreach (var field in options.IngestionTimeFields)
        {
            if (entry.Attributes.GetValueOrDefault(field) is { } value)
            {
                return value switch
                {
                    DateTimeOffset time => time,
                    long nanoseconds and > 1_000_000_000_000_000_000 => DateTimeOffset.UnixEpoch.AddTicks(nanoseconds / 100),
                    string text => Values.ParseTime(text),
                    _ => null,
                };
            }
        }

        return null;
    }

    /// <summary>
    /// A single late record is a matter of writing. When the file goes on in the past, its clock was probably changed.
    /// </summary>
    private void Order(State state)
    {
        foreach (var records in state.Files.Values)
        {
            records.Sort((a, b) => a.Line.CompareTo(b.Line));
            var latest = records[0].Entry.Timestamp!.Value;
            for (var i = 1; i < records.Count; i++)
            {
                var time = records[i].Entry.Timestamp!.Value;
                if (time >= latest)
                {
                    latest = time;
                    continue;
                }

                var back = latest - time;
                var following = records.Skip(i).Take(options.RecordsAfterStep).ToList();
                if (back >= options.SmallestStep && following.Count == options.RecordsAfterStep && following.TrueForAll(r => r.Entry.Timestamp < latest - (back / 2)))
                {
                    if (state.Jump is null || back > state.Jump)
                    {
                        (state.Jump, state.JumpAt) = (back, latest);
                    }

                    state.Example(ClockIssueKind.SuddenChange, records[i - 1].Entry);
                    state.Example(ClockIssueKind.SuddenChange, records[i].Entry);
                    latest = time;
                    continue;
                }

                state.OutOfOrder++;
                state.LargestDisorder = Max(state.LargestDisorder, back);
                state.Example(ClockIssueKind.OutOfOrder, records[i].Entry);
            }
        }

        state.Files.Clear();
    }

    private static ClockFacts Finish(State s) => new()
    {
        Origin = s.Name, Records = s.Records, WithoutTimestamp = s.Undated, UnreadTimestamps = s.Unread,
        Zone = (s.WithZone, s.WithoutZone) switch { (0, 0) => ZoneUse.Unknown, (_, 0) => ZoneUse.Stated, (0, _) => ZoneUse.Missing, _ => ZoneUse.Mixed },
        Precision = s.Records - s.Undated >= MinimumForPrecision ? Units[s.Unit] : null,
        Hosts = [.. s.Hosts], Sources = [.. s.Sources], OutOfOrder = s.OutOfOrder, LargestDisorder = s.LargestDisorder, JumpBack = s.Jump, JumpBackAt = s.JumpAt,
        NegativeDurations = s.Negative, Delayed = s.Delayed, LargestDelay = s.LargestDelay,
        Examples = s.Examples.ToDictionary(e => e.Key, e => (IReadOnlyList<LogEntry>)e.Value),
    };

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private sealed class State(string name)
    {
        public string Name { get; } = name;

        public int Records, Undated, Unread, Examined, WithZone, WithoutZone, Unit, Negative, Delayed, OutOfOrder;
        public TimeSpan LargestDelay, LargestDisorder;
        public TimeSpan? Jump;
        public DateTimeOffset? JumpAt;

        public SortedSet<string> Hosts { get; } = new(StringComparer.OrdinalIgnoreCase);

        public SortedSet<string> Sources { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<(string Source, string File), List<(long Line, LogEntry Entry)>> Files { get; } = [];

        public Dictionary<ClockIssueKind, List<LogEntry>> Examples { get; } = [];

        /// <summary>The unit can only become smaller: one exact value shows that the clock can be exact.</summary>
        public void Refine(DateTimeOffset time)
        {
            while (Unit < Units.Length - 1 && time.UtcTicks % Units[Unit].Ticks != 0)
            {
                Unit++;
            }
        }

        public void Example(ClockIssueKind kind, LogEntry entry)
        {
            var list = Examples.TryGetValue(kind, out var known) ? known : Examples[kind] = [];
            if (list.Count < MaxExamples)
            {
                list.Add(entry);
            }
        }
    }
}
