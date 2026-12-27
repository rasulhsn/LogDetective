using LogDetective.Application.ErrorAnalysis;
using LogDetective.Domain.Errors;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Analytics;

/// <summary>One time bucket of a volume chart, split by level.</summary>
public sealed record VolumeBucket(DateTimeOffset Start, long Total, long Errors, long Warnings);

public sealed record CountItem(string Name, long Count, double Share);

public sealed record AnalyticsReport
{
    public long TotalRecords { get; init; }

    public long RecordsWithoutTimestamp { get; init; }

    public long MalformedRecords { get; init; }

    public DateTimeOffset? First { get; init; }

    public DateTimeOffset? Last { get; init; }

    public TimeSpan BucketSize { get; init; }

    public IReadOnlyList<VolumeBucket> Volume { get; init; } = [];

    public IReadOnlyList<CountItem> Severities { get; init; } = [];

    public IReadOnlyList<CountItem> Services { get; init; } = [];

    public IReadOnlyList<CountItem> Hosts { get; init; } = [];

    public IReadOnlyList<CountItem> Sources { get; init; } = [];

    public IReadOnlyList<ErrorGroup> TopErrors { get; init; } = [];

    public long ErrorRecords { get; init; }
}

/// <summary>Coverage and totals of one source within a result set.</summary>
public sealed record SourceSummary
{
    public required string SourceId { get; init; }

    public long Records { get; init; }

    public long Errors { get; init; }

    public long Warnings { get; init; }

    public DateTimeOffset? First { get; init; }

    public DateTimeOffset? Last { get; init; }

    public IReadOnlyList<CountItem> Severities { get; init; } = [];
}

public sealed record ErrorGroupComparison(string Fingerprint, string DisplayName, long CountA, long CountB);

public sealed record SourceComparison
{
    public required SourceSummary A { get; init; }

    public required SourceSummary B { get; init; }

    /// <summary>Time range both sources cover; counts are only comparable inside it.</summary>
    public DateTimeOffset? OverlapFrom { get; init; }

    public DateTimeOffset? OverlapTo { get; init; }

    public IReadOnlyList<ErrorGroupComparison> OnlyInA { get; init; } = [];

    public IReadOnlyList<ErrorGroupComparison> OnlyInB { get; init; } = [];

    public IReadOnlyList<ErrorGroupComparison> InBoth { get; init; } = [];
}

/// <summary>
/// Statistics over a set of records that are already loaded (section 18). The figures describe exactly the records
/// given; whether those are all matching records is stated separately by the result's accuracy (FR-084).
/// </summary>
public static class ResultAnalytics
{
    private static readonly TimeSpan[] BucketSizes =
    [
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(1), TimeSpan.FromHours(3), TimeSpan.FromHours(6), TimeSpan.FromHours(12),
        TimeSpan.FromDays(1), TimeSpan.FromDays(7),
    ];

    public static AnalyticsReport Compute(IReadOnlyCollection<LogEntry> entries, int maxBuckets = 60, int topCount = 10, ErrorAnalysisOptions? errorOptions = null)
    {
        var accumulator = new ErrorGroupAccumulator(errorOptions ?? new ErrorAnalysisOptions());
        var severities = new Dictionary<LogSeverity, long>();
        var services = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var hosts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var sources = new Dictionary<string, long>(StringComparer.Ordinal);
        DateTimeOffset? first = null, last = null;
        long withoutTimestamp = 0, malformed = 0;

        foreach (var entry in entries)
        {
            Increment(severities, entry.Severity);
            Increment(services, string.IsNullOrWhiteSpace(entry.ServiceName) ? "(none)" : entry.ServiceName);
            Increment(hosts, string.IsNullOrWhiteSpace(entry.HostName) ? "(none)" : entry.HostName);
            Increment(sources, entry.SourceId);
            if (entry.IsMalformed)
            {
                malformed++;
            }

            if (entry.Timestamp is { } ts)
            {
                first = first is null || ts < first ? ts : first;
                last = last is null || ts > last ? ts : last;
            }
            else
            {
                withoutTimestamp++;
            }

            accumulator.Add(entry);
        }

        var total = entries.Count;
        var bucket = ChooseBucket(first, last, maxBuckets);
        var volume = BuildVolume(entries, first, last, bucket);

        return new AnalyticsReport
        {
            TotalRecords = total,
            RecordsWithoutTimestamp = withoutTimestamp,
            MalformedRecords = malformed,
            First = first,
            Last = last,
            BucketSize = bucket,
            Volume = volume,
            Severities = severities.OrderByDescending(p => p.Key).Select(p => new CountItem(p.Key.ToString(), p.Value, Share(p.Value, total))).ToList(),
            Services = Top(services, total, topCount),
            Hosts = Top(hosts, total, topCount),
            Sources = Top(sources, total, topCount),
            TopErrors = accumulator.Snapshot(bucket).Take(topCount).ToList(),
            ErrorRecords = accumulator.ErrorRecordCount,
        };
    }

    public static SourceComparison Compare(IReadOnlyCollection<LogEntry> entries, string sourceA, string sourceB, ErrorAnalysisOptions? errorOptions = null)
    {
        var a = entries.Where(e => e.SourceId == sourceA).ToList();
        var b = entries.Where(e => e.SourceId == sourceB).ToList();
        var summaryA = Summarize(sourceA, a);
        var summaryB = Summarize(sourceB, b);

        var groupsA = Groups(a, errorOptions);
        var groupsB = Groups(b, errorOptions);
        var onlyA = new List<ErrorGroupComparison>();
        var onlyB = new List<ErrorGroupComparison>();
        var both = new List<ErrorGroupComparison>();
        foreach (var group in groupsA.Values)
        {
            if (groupsB.TryGetValue(group.Fingerprint, out var other))
            {
                both.Add(new ErrorGroupComparison(group.Fingerprint, group.DisplayName, group.Count, other.Count));
            }
            else
            {
                onlyA.Add(new ErrorGroupComparison(group.Fingerprint, group.DisplayName, group.Count, 0));
            }
        }

        foreach (var group in groupsB.Values.Where(g => !groupsA.ContainsKey(g.Fingerprint)))
        {
            onlyB.Add(new ErrorGroupComparison(group.Fingerprint, group.DisplayName, 0, group.Count));
        }

        DateTimeOffset? overlapFrom = null, overlapTo = null;
        if (summaryA.First is { } fa && summaryA.Last is { } la && summaryB.First is { } fb && summaryB.Last is { } lb)
        {
            var from = fa > fb ? fa : fb;
            var to = la < lb ? la : lb;
            if (from <= to)
            {
                overlapFrom = from;
                overlapTo = to;
            }
        }

        return new SourceComparison
        {
            A = summaryA,
            B = summaryB,
            OverlapFrom = overlapFrom,
            OverlapTo = overlapTo,
            OnlyInA = onlyA.OrderByDescending(g => g.CountA).ToList(),
            OnlyInB = onlyB.OrderByDescending(g => g.CountB).ToList(),
            InBoth = both.OrderByDescending(g => g.CountA + g.CountB).ToList(),
        };
    }

    public static TimeSpan ChooseBucket(DateTimeOffset? first, DateTimeOffset? last, int maxBuckets)
    {
        if (first is null || last is null || maxBuckets < 1)
        {
            return TimeSpan.FromMinutes(1);
        }

        var span = last.Value - first.Value;
        foreach (var size in BucketSizes)
        {
            if (span.Ticks / size.Ticks < maxBuckets)
            {
                return size;
            }
        }

        return TimeSpan.FromTicks(Math.Max(BucketSizes[^1].Ticks, span.Ticks / maxBuckets + 1));
    }

    private static List<VolumeBucket> BuildVolume(IEnumerable<LogEntry> entries, DateTimeOffset? first, DateTimeOffset? last, TimeSpan bucket)
    {
        if (first is null || last is null)
        {
            return [];
        }

        var origin = Floor(first.Value.ToUniversalTime(), bucket);
        var count = (int)((last.Value.ToUniversalTime() - origin).Ticks / bucket.Ticks) + 1;
        var totals = new long[count];
        var errors = new long[count];
        var warnings = new long[count];
        foreach (var entry in entries)
        {
            if (entry.Timestamp is not { } ts)
            {
                continue;
            }

            var index = (int)((ts.ToUniversalTime() - origin).Ticks / bucket.Ticks);
            totals[index]++;
            switch (entry.Severity)
            {
                case LogSeverity.Error or LogSeverity.Critical:
                    errors[index]++;
                    break;
                case LogSeverity.Warning:
                    warnings[index]++;
                    break;
            }
        }

        return Enumerable.Range(0, count)
            .Select(i => new VolumeBucket(origin + TimeSpan.FromTicks(bucket.Ticks * i), totals[i], errors[i], warnings[i]))
            .ToList();
    }

    private static SourceSummary Summarize(string sourceId, IReadOnlyCollection<LogEntry> entries)
    {
        var stamped = entries.Where(e => e.Timestamp is not null).Select(e => e.Timestamp!.Value).ToList();
        return new SourceSummary
        {
            SourceId = sourceId,
            Records = entries.Count,
            Errors = entries.LongCount(e => e.Severity is LogSeverity.Error or LogSeverity.Critical),
            Warnings = entries.LongCount(e => e.Severity == LogSeverity.Warning),
            First = stamped.Count == 0 ? null : stamped.Min(),
            Last = stamped.Count == 0 ? null : stamped.Max(),
            Severities = entries.GroupBy(e => e.Severity).OrderByDescending(g => g.Key)
                .Select(g => new CountItem(g.Key.ToString(), g.LongCount(), Share(g.LongCount(), entries.Count))).ToList(),
        };
    }

    private static Dictionary<string, ErrorGroup> Groups(IEnumerable<LogEntry> entries, ErrorAnalysisOptions? options)
    {
        var accumulator = new ErrorGroupAccumulator(options ?? new ErrorAnalysisOptions());
        accumulator.AddRange(entries);
        return accumulator.Snapshot().ToDictionary(g => g.Fingerprint, StringComparer.Ordinal);
    }

    private static DateTimeOffset Floor(DateTimeOffset value, TimeSpan bucket) =>
        new(value.UtcTicks - value.UtcTicks % bucket.Ticks, TimeSpan.Zero);

    private static List<CountItem> Top(Dictionary<string, long> counts, long total, int topCount) =>
        counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Take(topCount)
            .Select(p => new CountItem(p.Key, p.Value, Share(p.Value, total))).ToList();

    private static double Share(long count, long total) => total == 0 ? 0 : (double)count / total;

    private static void Increment<TKey>(Dictionary<TKey, long> counts, TKey key)
        where TKey : notnull =>
        counts[key] = counts.GetValueOrDefault(key) + 1;
}
