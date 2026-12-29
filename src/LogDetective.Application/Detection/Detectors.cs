using LogDetective.Application.Common;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Application.Tracing;
using LogDetective.Domain.Detection;
using LogDetective.Domain.Errors;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Detection;

/// <summary>Operations that took much longer than usual, and those that determine the duration of whole transactions.</summary>
public sealed class LatencyDetector : IDetector
{
    private readonly ErrorFingerprinter _patterns = new();

    public string Id => "latency";

    public string Name => "Slow operations and bottlenecks";

    public string Description => "Compares the durations of the same operation. Uses only durations that are in the logs.";

    public IReadOnlyList<DetectorSetting> Settings { get; } =
    [
        new("factor", "Times slower than usual", DetectorSettingKind.Number, "3", "Compared with the median of the same operation", 1),
        new("minimum", "Ignore below", DetectorSettingKind.Duration, "200ms", "Faster operations are never reported"),
        new("samples", "Needed measurements", DetectorSettingKind.Number, "10", "Operations measured less often are not judged", 3),
        new("share", "Bottleneck share", DetectorSettingKind.Number, "0.5", "Part of the critical path of all transactions, from 0 to 1"),
    ];

    public IEnumerable<Finding> Detect(DetectionInput input, DetectorValues values, CancellationToken cancellationToken)
    {
        var minimum = values.Duration("minimum");
        var operations = input.Entries.Select(e => (Entry: e, Timing: SpanTiming.TryRead(e))).Where(t => t.Timing is not null)
            .GroupBy(t => (Service: DetectionInput.ServiceOf(t.Entry), Operation: _patterns.NormalizeText(FirstLine(t.Entry.Body))))
            .Where(g => g.Count() >= values.Number("samples"));
        foreach (var operation in operations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var median = TimeSpan.FromMilliseconds(Numbers.Median(operation.Select(t => t.Timing!.Value.Duration.TotalMilliseconds)));
            var slow = operation.Where(t => t.Timing!.Value.Duration >= minimum && t.Timing.Value.Duration > median * values.Number("factor")).OrderByDescending(t => t.Timing!.Value.Duration).ToList();
            if (slow.Count > 0)
            {
                yield return new Finding($"{operation.Key.Service}: {slow.Count} unusually slow operations", $"'{operation.Key.Operation}' usually takes {DurationText.Humanize(median)} " +
                        $"({operation.Count():N0} measurements). {slow.Count:N0} took more than {values.Number("factor"):0.#} times as long, up to {DurationText.Humanize(slow[0].Timing!.Value.Duration)}.",
                        FindingSeverity.Warning, FindingBasis.Statistical) { Service = operation.Key.Service }.WithEvidence(slow.Select(t => t.Entry).ToList());
            }
        }

        // Which service accounts for the critical path, over all transactions that were measured completely enough.
        var traces = input.Transactions.Select(TraceBuilder.Build).Where(t => t.Rows.Any(r => r.IsBottleneck)).ToList();
        if (traces.Count < values.Number("samples"))
        {
            yield break;
        }

        foreach (var service in traces.Select(t => t.Rows.First(r => r.IsBottleneck)).GroupBy(r => r.Service, StringComparer.OrdinalIgnoreCase)
                     .Where(g => (double)g.Count() / traces.Count >= values.Number("share")))
        {
            yield return new Finding($"{service.Key} is most often the bottleneck",
                $"In {service.Count():N0} of {traces.Count:N0} measured transactions, an operation of {service.Key} has the largest part of the critical path. Making other operations faster would hardly shorten them.",
                FindingSeverity.Information, FindingBasis.Observed) { Service = service.Key }.WithEvidence(service.OrderByDescending(r => r.Duration).Select(r => r.Entries[0]).ToList());
        }
    }

    internal static string FirstLine(string text)
    {
        var end = text.AsSpan().IndexOfAny('\r', '\n');
        return end < 0 ? text : text[..end];
    }
}

/// <summary>The same operation again and again within one transaction.</summary>
public sealed class RetryStormDetector : IDetector
{
    private readonly ErrorFingerprinter _patterns = new();

    public string Id => "retry-storm";

    public string Name => "Retry storms and loops";

    public string Description => "Finds operations that one transaction repeats many times in a short period.";

    public IReadOnlyList<DetectorSetting> Settings { get; } =
    [
        new("repeats", "Repetitions", DetectorSettingKind.Number, "3", "Occurrences of one operation in one transaction", 2),
        new("window", "Within", DetectorSettingKind.Duration, "1m", "The repetitions must be this close together"),
        new("storm", "Transactions for a storm", DetectorSettingKind.Number, "10", "Affected transactions from which the finding is critical", 1),
    ];

    public IEnumerable<Finding> Detect(DetectionInput input, DetectorValues values, CancellationToken cancellationToken)
    {
        var needed = Math.Max(2, values.Count("repeats"));
        var window = values.Duration("window");
        var found = new Dictionary<(string Service, string Operation), (int Transactions, int Largest, List<LogEntry> Records)>();
        foreach (var transaction in input.Transactions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var group in transaction.Confirmed.Where(m => m.Time is not null).GroupBy(m => (DetectionInput.ServiceOf(m.Entry), _patterns.NormalizeText(LatencyDetector.FirstLine(m.Entry.Body)))))
            {
                var members = group.ToList();
                var largest = 0;
                for (int from = 0, to = 0; to < members.Count; to++)
                {
                    while (members[to].Time - members[from].Time > window)
                    {
                        from++;
                    }

                    largest = Math.Max(largest, to - from + 1);
                }

                if (largest >= needed)
                {
                    var known = found.GetValueOrDefault(group.Key, (0, 0, []));
                    known.Records.AddRange(members.Select(m => m.Entry));
                    found[group.Key] = (known.Transactions + 1, Math.Max(known.Largest, largest), known.Records);
                }
            }
        }

        foreach (var (key, value) in found)
        {
            yield return new Finding($"{key.Service}: repeated up to {value.Largest} times",
                $"'{key.Operation}' occurs at least {needed} times within {DurationText.Humanize(window)} in {value.Transactions:N0} transactions. Retries or a loop are the usual reasons.",
                value.Transactions >= values.Number("storm") ? FindingSeverity.Critical : FindingSeverity.Warning, FindingBasis.Observed) { Service = key.Service }.WithEvidence(value.Records);
        }
    }
}

/// <summary>Identical records with the same key, such as a payment that was executed twice.</summary>
public sealed class DuplicateOperationDetector : IDetector
{
    private readonly ErrorFingerprinter _patterns = new();

    public string Id => "duplicates";

    public string Name => "Duplicate operations";

    public string Description => "Finds records of one service with the same text and the same key that should be unique.";

    public IReadOnlyList<DetectorSetting> Settings { get; } =
    [
        new("key", "Key", DetectorSettingKind.Expression, "correlation_id", "Field or expression that identifies the operation"),
        new("window", "Within", DetectorSettingKind.Duration, "5m", "Longest time between the duplicates"),
    ];

    public IEnumerable<Finding> Detect(DetectionInput input, DetectorValues values, CancellationToken cancellationToken)
    {
        var read = input.Compile(values.Text("key"));
        var window = values.Duration("window");
        var last = new Dictionary<(string, string, string), LogEntry>();
        var found = new Dictionary<(string Service, string Operation), List<LogEntry>>();
        foreach (var entry in input.Dated)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Values.ToText(read(entry)) is not { Length: > 0 } key)
            {
                continue;
            }

            var service = DetectionInput.ServiceOf(entry);
            if (last.TryGetValue((service, key, entry.Body), out var earlier) && entry.Timestamp - earlier.Timestamp <= window)
            {
                var group = (service, _patterns.NormalizeText(LatencyDetector.FirstLine(entry.Body)));
                (found.TryGetValue(group, out var list) ? list : found[group] = []).AddRange([earlier, entry]);
            }

            last[(service, key, entry.Body)] = entry;
        }

        foreach (var (key, records) in found)
        {
            var distinct = records.Distinct().ToList();
            yield return new Finding($"{key.Service}: {records.Count / 2:N0} duplicate records", $"'{key.Operation}' was logged more than once with the same {values.Text("key")} within {DurationText.Humanize(window)}. " +
                "The operation may have run twice, or its record may have been delivered twice.", FindingSeverity.Warning, FindingBasis.Observed) { Service = key.Service }.WithEvidence(distinct);
        }
    }
}

/// <summary>Intervals in which a service logged far more errors than usual.</summary>
public sealed class ErrorBurstDetector : IDetector
{
    public string Id => "error-burst";

    public string Name => "Error bursts";

    public string Description => "Counts the errors of each service per interval and reports sudden peaks.";

    public IReadOnlyList<DetectorSetting> Settings { get; } =
    [
        new("interval", "Interval", DetectorSettingKind.Duration, "1m", "Errors are counted per interval"),
        new("minimum", "Fewest errors", DetectorSettingKind.Number, "5", "Smaller peaks are not reported", 1),
        new("deviations", "Deviations", DetectorSettingKind.Number, "4", "How far above the usual number, in typical deviations"),
    ];

    public IEnumerable<Finding> Detect(DetectionInput input, DetectorValues values, CancellationToken cancellationToken)
    {
        foreach (var service in input.Dated.GroupBy(DetectionInput.ServiceOf, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var series = Series.Count(service.Where(DetectionInput.IsError), input.Dated, values.Duration("interval"));
            var (median, deviation) = Numbers.Robust(series.Counts);
            var limit = Math.Max(values.Number("minimum"), median + (values.Number("deviations") * Math.Max(1, deviation)));
            foreach (var (from, to) in series.Runs(c => c >= limit))
            {
                var start = series.TimeAt(from);
                var end = series.TimeAt(to + 1);
                var records = service.Where(e => DetectionInput.IsError(e) && e.Timestamp >= start && e.Timestamp < end).ToList();
                yield return new Finding($"{service.Key}: {records.Count:N0} errors in {DurationText.Humanize(end - start)}",
                    $"Usually there are {median:0.#} errors per {DurationText.Humanize(series.Interval)}. The peak starts at {start.ToLocalTime():yyyy-MM-dd HH:mm:ss}.",
                    FindingSeverity.Critical, FindingBasis.Statistical) { Service = service.Key }.WithEvidence(records);
            }
        }
    }
}

/// <summary>Counts per interval over the period of the whole input.</summary>
internal sealed record Series(DateTimeOffset Start, TimeSpan Interval, double[] Counts)
{
    private const int MaxIntervals = 20_000;

    public static Series Count(IEnumerable<LogEntry> entries, IReadOnlyList<LogEntry> all, TimeSpan interval)
    {
        if (all.Count == 0)
        {
            return new Series(default, interval, []);
        }

        var start = all[0].Timestamp!.Value;
        var range = all[^1].Timestamp!.Value - start;

        // A few records with a wrong date must not create millions of intervals.
        interval = range / interval > MaxIntervals ? range / MaxIntervals : interval;
        var counts = new double[(int)(range / interval) + 1];
        foreach (var entry in entries)
        {
            counts[Math.Min(counts.Length - 1, (int)((entry.Timestamp!.Value - start) / interval))]++;
        }

        return new Series(start, interval, counts);
    }

    public DateTimeOffset TimeAt(int index) => Start + (Interval * index);

    /// <summary>Neighbouring intervals that satisfy the condition.</summary>
    public IEnumerable<(int From, int To)> Runs(Func<double, bool> condition)
    {
        for (var i = 0; i < Counts.Length; i++)
        {
            if (condition(Counts[i]))
            {
                var from = i;
                while (i + 1 < Counts.Length && condition(Counts[i + 1]))
                {
                    i++;
                }

                yield return (from, i);
            }
        }
    }
}

/// <summary>Errors that move through several services of one transaction.</summary>
public sealed class FailurePropagationDetector : IDetector
{
    public string Id => "propagation";

    public string Name => "Failure propagation";

    public string Description => "Orders the errors of each transaction and shows in which service they appear first.";

    public IReadOnlyList<DetectorSetting> Settings { get; } =
        [new("transactions", "Transactions", DetectorSettingKind.Number, "1", "Fewest transactions with the same path", 1)];

    public IEnumerable<Finding> Detect(DetectionInput input, DetectorValues values, CancellationToken cancellationToken)
    {
        var paths = new Dictionary<string, List<(LogEntry First, List<LogEntry> Errors, bool IsLinked)>>();
        foreach (var transaction in input.Transactions.Where(t => t.ErrorCount > 1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var errors = transaction.Confirmed.Where(m => m.Time is not null && DetectionInput.IsError(m.Entry)).ToList();
            var services = errors.Select(e => DetectionInput.ServiceOf(e.Entry)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (services.Count < 2)
            {
                continue;
            }

            // A failing span below another failing span is better evidence than the order of time alone.
            var ancestors = errors.Select(e => e.Entry).Where(e => e.SpanId is not null).ToList();
            var linked = ancestors.Any(e => FieldResolver.ParentSpanId(e) is { } parent && ancestors.Any(a => parent.Equals(a.SpanId, StringComparison.OrdinalIgnoreCase)));
            var path = string.Join(" → ", services);
            (paths.TryGetValue(path, out var list) ? list : paths[path] = []).Add((errors[0].Entry, errors.Select(e => e.Entry).ToList(), linked));
        }

        foreach (var (path, cases) in paths.Where(p => p.Value.Count >= values.Number("transactions")))
        {
            var linked = cases.Count(c => c.IsLinked);
            yield return new Finding($"Errors spread: {path}",
                $"In {cases.Count:N0} transactions the errors appear in this order. {DetectionInput.ServiceOf(cases[0].First)} is therefore the suspected origin. " +
                (linked > 0 ? $"In {linked:N0} of them span references connect the failing operations." : "Only the order of time supports this; the clocks of the services must agree."),
                FindingSeverity.Critical, FindingBasis.SuspectedCause) { Service = DetectionInput.ServiceOf(cases[0].First) }.WithEvidence(cases.SelectMany(c => c.Errors).ToList());
        }
    }
}

/// <summary>Errors that did not occur in the earlier part of the loaded period.</summary>
public sealed class FirstSeenErrorDetector : IDetector
{
    private readonly ErrorFingerprinter _fingerprinter = new();

    public string Id => "first-seen";

    public string Name => "New errors";

    public string Description => "Reports kinds of errors that appear for the first time after a quiet beginning.";

    public IReadOnlyList<DetectorSetting> Settings { get; } =
        [new("baseline", "Quiet beginning", DetectorSettingKind.Number, "0.2", "Part of the loaded period without the error, from 0 to 1")];

    public IEnumerable<Finding> Detect(DetectionInput input, DetectorValues values, CancellationToken cancellationToken)
    {
        if (input.Dated.Count == 0)
        {
            yield break;
        }

        var start = input.Dated[0].Timestamp!.Value;
        var quiet = (input.Dated[^1].Timestamp!.Value - start) * Math.Min(1, values.Number("baseline"));
        foreach (var group in input.Dated.Where(ErrorFingerprinter.IsErrorCandidate).GroupBy(e => _fingerprinter.Compute(e).Fingerprint))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var records = group.ToList();
            if (quiet > TimeSpan.Zero && records[0].Timestamp - start >= quiet)
            {
                yield return new Finding($"New error: {_fingerprinter.Compute(records[0]).DisplayName}",
                    $"First seen at {records[0].Timestamp!.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss}, {DurationText.Humanize(records[0].Timestamp!.Value - start)} after the first loaded record. {records.Count:N0} occurrences. " +
                    "Older logs that are not loaded can contain it too.", FindingSeverity.Warning, FindingBasis.Observed) { Service = DetectionInput.ServiceOf(records[0]) }.WithEvidence(records);
            }
        }
    }
}

/// <summary>Compares each version of a service with the version before it.</summary>
public sealed class DeploymentDetector : IDetector
{
    public string Id => "deployment";

    public string Name => "Deployment comparison";

    public string Description => "Compares the share of errors and the durations of consecutive versions of a service.";

    public IReadOnlyList<DetectorSetting> Settings { get; } =
    [
        new("version", "Version", DetectorSettingKind.Expression, "coalesce(version, service_version, service.version)", "Field or expression with the version of the service"),
        new("samples", "Needed records", DetectorSettingKind.Number, "50", "Versions with fewer records are not compared", 5),
        new("confidence", "Deviations", DetectorSettingKind.Number, "3", "How clearly the shares of errors must differ, in standard deviations"),
        new("slower", "Times slower", DetectorSettingKind.Number, "1.5", "Change of the median duration that is reported", 1),
    ];

    public IEnumerable<Finding> Detect(DetectionInput input, DetectorValues values, CancellationToken cancellationToken)
    {
        var read = input.Compile(values.Text("version"));
        foreach (var service in input.Dated.GroupBy(DetectionInput.ServiceOf, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var versions = service.Select(e => (Entry: e, Version: Values.ToText(read(e)))).Where(v => v.Version is not null)
                .GroupBy(v => v.Version!, v => v.Entry).Select(g => (Version: g.Key, Entries: g.ToList())).Where(v => v.Entries.Count >= values.Number("samples")).ToList();
            for (var i = 1; i < versions.Count; i++)
            {
                var (before, after) = (versions[i - 1], versions[i]);
                var (failed1, failed2) = (before.Entries.Count(DetectionInput.IsError), after.Entries.Count(DetectionInput.IsError));
                var (rate1, rate2) = ((double)failed1 / before.Entries.Count, (double)failed2 / after.Entries.Count);
                var pooled = (double)(failed1 + failed2) / (before.Entries.Count + after.Entries.Count);
                var error = Math.Sqrt(pooled * (1 - pooled) * ((1.0 / before.Entries.Count) + (1.0 / after.Entries.Count)));
                if (error > 0 && Math.Abs(rate2 - rate1) / error >= values.Number("confidence"))
                {
                    var worse = rate2 > rate1;
                    yield return new Finding($"{service.Key} {after.Version}: {(worse ? "more" : "fewer")} errors than {before.Version}",
                        $"Share of errors: {Numbers.Percent(rate1)} of {before.Entries.Count:N0} records before, {Numbers.Percent(rate2)} of {after.Entries.Count:N0} after. The change coincides with the new version; that alone does not prove that it is the reason.",
                        worse ? FindingSeverity.Critical : FindingSeverity.Information, FindingBasis.Statistical) { Service = service.Key }.WithEvidence((worse ? after : before).Entries.Where(DetectionInput.IsError).ToList());
                }

                var (time1, time2) = (Durations(before.Entries), Durations(after.Entries));
                var factor = values.Number("slower");
                if (time1.Count >= values.Number("samples") && time2.Count >= values.Number("samples") && Numbers.Median(time1) is > 0 and var m1 && Numbers.Median(time2) is var m2 && m2 >= m1 * factor)
                {
                    yield return new Finding($"{service.Key} {after.Version}: slower than {before.Version}",
                        $"Median duration: {DurationText.Humanize(TimeSpan.FromMilliseconds(m1))} before, {DurationText.Humanize(TimeSpan.FromMilliseconds(m2))} after. The change coincides with the new version; that alone does not prove that it is the reason.",
                        FindingSeverity.Warning, FindingBasis.Statistical) { Service = service.Key }.WithEvidence(after.Entries);
                }
            }
        }

        static List<double> Durations(List<LogEntry> entries) => entries.Select(e => SpanTiming.TryRead(e)?.Duration.TotalMilliseconds).OfType<double>().ToList();
    }
}

/// <summary>Periods in which a source that normally writes all the time was silent.</summary>
public sealed class MissingIntervalDetector : IDetector
{
    public string Id => "missing-interval";

    public string Name => "Missing log intervals";

    public string Description => "Finds gaps in the records of each service that are much longer than its usual pauses.";

    public IReadOnlyList<DetectorSetting> Settings { get; } =
    [
        new("minimum", "Shortest gap", DetectorSettingKind.Duration, "2m", "Shorter gaps are not reported"),
        new("factor", "Times longer than usual", DetectorSettingKind.Number, "20", "Compared with the median pause between records", 1),
        new("samples", "Needed records", DetectorSettingKind.Number, "20", "Services with fewer records are not judged", 3),
    ];

    public IEnumerable<Finding> Detect(DetectionInput input, DetectorValues values, CancellationToken cancellationToken)
    {
        foreach (var service in input.Dated.GroupBy(DetectionInput.ServiceOf, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var records = service.ToList();
            if (records.Count < values.Number("samples"))
            {
                continue;
            }

            var pauses = records.Zip(records.Skip(1), (a, b) => (b.Timestamp!.Value - a.Timestamp!.Value).TotalMilliseconds).ToList();
            var limit = Math.Max(values.Duration("minimum").TotalMilliseconds, Numbers.Median(pauses) * values.Number("factor"));
            for (var i = 0; i < pauses.Count; i++)
            {
                if (pauses[i] >= limit)
                {
                    yield return new Finding($"{service.Key}: no records for {DurationText.Humanize(TimeSpan.FromMilliseconds(pauses[i]))}",
                        $"Between {records[i].Timestamp!.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss} and {records[i + 1].Timestamp!.Value.ToLocalTime():HH:mm:ss} nothing was logged. The service may have been stopped, idle, or its logs may be missing.",
                        FindingSeverity.Warning, FindingBasis.Observed) { Service = service.Key }.WithEvidence([records[i], records[i + 1]]);
                }
            }
        }
    }
}

/// <summary>Unusual changes of the number of records of a message pattern.</summary>
public sealed class VolumeAnomalyDetector : IDetector
{
    public string Id => "volume";

    public string Name => "Unusual message volume";

    public string Description => "Counts every message pattern per interval and reports numbers far from the median, up or down.";

    public IReadOnlyList<DetectorSetting> Settings { get; } =
    [
        new("interval", "Interval", DetectorSettingKind.Duration, "1m", "Messages are counted per interval"),
        new("deviations", "Deviations", DetectorSettingKind.Number, "6", "Distance from the median, in typical deviations"),
        new("intervals", "Needed intervals", DetectorSettingKind.Number, "10", "Shorter recordings are not judged", 5),
        new("difference", "Smallest difference", DetectorSettingKind.Number, "10", "In records per interval", 1),
    ];

    public IEnumerable<Finding> Detect(DetectionInput input, DetectorValues values, CancellationToken cancellationToken)
    {
        var miner = new TemplateMiner();
        var groups = new Dictionary<LogTemplate, List<LogEntry>>();
        foreach (var entry in input.Dated)
        {
            if (miner.Add(entry) is { } template)
            {
                (groups.TryGetValue(template, out var list) ? list : groups[template] = []).Add(entry);
            }
        }

        foreach (var (template, entries) in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var series = Series.Count(entries, input.Dated, values.Duration("interval"));
            if (series.Counts.Length < values.Number("intervals"))
            {
                yield break;
            }

            // The last interval is usually not complete.
            var complete = series.Counts[..^1];
            var (median, deviation) = Numbers.Robust(complete);
            var limit = Math.Max(values.Number("difference"), values.Number("deviations") * Math.Max(1, deviation));
            var unusual = (series with { Counts = complete }).Runs(c => Math.Abs(c - median) >= limit).ToList();
            foreach (var (from, to) in unusual)
            {
                var (start, end) = (series.TimeAt(from), series.TimeAt(to + 1));
                var records = entries.Where(e => e.Timestamp >= start && e.Timestamp < end).ToList();
                var more = complete[from] > median;
                var finding = new Finding($"{(more ? "Many more" : "Far fewer")} messages: {template.Text}",
                    $"Usually {median:0.#} per {DurationText.Humanize(series.Interval)}; {complete[from..(to + 1)].Average():0.#} between {start.ToLocalTime():yyyy-MM-dd HH:mm:ss} and {end.ToLocalTime():HH:mm:ss}.",
                    template.Errors > 0 && more ? FindingSeverity.Warning : FindingSeverity.Information, FindingBasis.Statistical) { Service = template.Services.Min, Start = start, End = end };
                yield return records.Count == 0 ? finding : finding.WithEvidence(records);
            }
        }
    }
}

/// <summary>Warnings and errors whose message pattern hardly ever occurs.</summary>
public sealed class RareMessageDetector : IDetector
{
    public string Id => "rare";

    public string Name => "Rare warnings and errors";

    public string Description => "Finds message patterns that occur only a few times among many records.";

    public IReadOnlyList<DetectorSetting> Settings { get; } =
    [
        new("occurrences", "Most occurrences", DetectorSettingKind.Number, "2", "Patterns that occur more often are not rare", 1),
        new("records", "Needed records", DetectorSettingKind.Number, "500", "In a small set every message is rare", 10),
    ];

    public IEnumerable<Finding> Detect(DetectionInput input, DetectorValues values, CancellationToken cancellationToken)
    {
        if (input.Entries.Count < values.Number("records"))
        {
            yield break;
        }

        var miner = new TemplateMiner();
        var records = input.Entries.Where(e => e.Severity is >= LogSeverity.Warning and not LogSeverity.Unknown).ToLookup(miner.Add);
        foreach (var template in miner.Templates.Where(t => t.Count <= values.Number("occurrences")))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new Finding($"Rare: {template.Text}", $"Occurs {template.Count} time(s) in {input.Entries.Count:N0} records.", FindingSeverity.Information, FindingBasis.Statistical)
                { Service = template.Services.Min }.WithEvidence(records[template].ToList());
        }
    }
}
