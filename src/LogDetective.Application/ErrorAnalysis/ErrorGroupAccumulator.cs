using LogDetective.Domain.Errors;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.ErrorAnalysis;

public sealed record ErrorAnalysisOptions
{
    public int MaxExamplesPerGroup { get; init; } = 5;

    /// <summary>Records kept per group for drill-down (FR-076). Counts stay exact beyond this bound.</summary>
    public int MaxRecordsPerGroup { get; init; } = 5_000;

    public int MaxCorrelationIdsPerGroup { get; init; } = 100;

    public FingerprintOptions Fingerprint { get; init; } = FingerprintOptions.Default;
}

/// <summary>
/// Groups error records incrementally by deterministic fingerprint (FR-073..076). Memory is bounded per group;
/// counts, first/last seen and per-minute trend data stay exact.
/// </summary>
public sealed class ErrorGroupAccumulator(ErrorAnalysisOptions options)
{
    private readonly ErrorFingerprinter _fingerprinter = new(options.Fingerprint);
    private readonly Dictionary<string, GroupState> _groups = new(StringComparer.Ordinal);

    public ErrorGroupAccumulator() : this(new ErrorAnalysisOptions())
    {
    }

    public int GroupCount => _groups.Count;

    public long ErrorRecordCount { get; private set; }

    /// <summary>Adds a record. Returns the fingerprint when it is an error candidate, otherwise null.</summary>
    public string? Add(LogEntry entry)
    {
        if (!ErrorFingerprinter.IsErrorCandidate(entry))
        {
            return null;
        }

        var signature = _fingerprinter.Compute(entry);
        if (!_groups.TryGetValue(signature.Fingerprint, out var group))
        {
            group = new GroupState(signature);
            _groups.Add(signature.Fingerprint, group);
        }

        group.Add(entry, options);
        ErrorRecordCount++;
        return signature.Fingerprint;
    }

    public void AddRange(IEnumerable<LogEntry> entries)
    {
        foreach (var entry in entries)
        {
            Add(entry);
        }
    }

    public IReadOnlyList<LogEntry> GetRecords(string fingerprint) =>
        _groups.TryGetValue(fingerprint, out var group) ? group.Records : [];

    public bool IsTruncated(string fingerprint) =>
        _groups.TryGetValue(fingerprint, out var group) && group.Count > group.Records.Count;

    /// <summary>Returns groups ordered by count, with the trend re-bucketed to <paramref name="trendBucket"/>.</summary>
    public IReadOnlyList<ErrorGroup> Snapshot(TimeSpan? trendBucket = null)
    {
        var bucket = trendBucket ?? ChooseBucket();
        return _groups.Values
            .Select(g => g.ToGroup(bucket))
            .OrderByDescending(g => g.Count)
            .ThenBy(g => g.Fingerprint, StringComparer.Ordinal)
            .ToList();
    }

    public void Clear()
    {
        _groups.Clear();
        ErrorRecordCount = 0;
    }

    private TimeSpan ChooseBucket()
    {
        DateTimeOffset? first = null;
        DateTimeOffset? last = null;
        foreach (var group in _groups.Values)
        {
            if (group.FirstSeen is { } f && (first is null || f < first))
            {
                first = f;
            }

            if (group.LastSeen is { } l && (last is null || l > last))
            {
                last = l;
            }
        }

        if (first is null || last is null)
        {
            return TimeSpan.FromHours(1);
        }

        var span = last.Value - first.Value;
        return span switch
        {
            _ when span <= TimeSpan.FromHours(2) => TimeSpan.FromMinutes(1),
            _ when span <= TimeSpan.FromDays(1) => TimeSpan.FromMinutes(15),
            _ when span <= TimeSpan.FromDays(7) => TimeSpan.FromHours(1),
            _ => TimeSpan.FromDays(1),
        };
    }

    private sealed class GroupState(ErrorSignature signature)
    {
        private readonly HashSet<string> _services = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _hosts = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _correlationIds = new(StringComparer.Ordinal);
        private readonly Dictionary<long, long> _perMinute = [];

        public List<LogEntry> Records { get; } = [];

        public long Count { get; private set; }

        public DateTimeOffset? FirstSeen { get; private set; }

        public DateTimeOffset? LastSeen { get; private set; }

        public void Add(LogEntry entry, ErrorAnalysisOptions options)
        {
            Count++;
            if (Records.Count < options.MaxRecordsPerGroup)
            {
                Records.Add(entry);
            }

            if (entry.ServiceName is { } service)
            {
                _services.Add(service);
            }

            if (entry.HostName is { } host)
            {
                _hosts.Add(host);
            }

            var id = entry.CorrelationId ?? entry.TraceId;
            if (id is not null && _correlationIds.Count < options.MaxCorrelationIdsPerGroup)
            {
                _correlationIds.Add(id);
            }

            if (entry.Timestamp is { } ts)
            {
                if (FirstSeen is null || ts < FirstSeen)
                {
                    FirstSeen = ts;
                }

                if (LastSeen is null || ts > LastSeen)
                {
                    LastSeen = ts;
                }

                var minute = ts.UtcTicks / TimeSpan.TicksPerMinute;
                _perMinute[minute] = _perMinute.GetValueOrDefault(minute) + 1;
            }
        }

        public ErrorGroup ToGroup(TimeSpan bucket)
        {
            var bucketMinutes = Math.Max(1, (long)bucket.TotalMinutes);
            var trend = _perMinute
                .GroupBy(kv => kv.Key / bucketMinutes * bucketMinutes)
                .OrderBy(g => g.Key)
                .Select(g => new KeyValuePair<DateTimeOffset, long>(
                    new DateTimeOffset(g.Key * TimeSpan.TicksPerMinute, TimeSpan.Zero),
                    g.Sum(kv => kv.Value)))
                .ToList();

            return new ErrorGroup
            {
                Fingerprint = signature.Fingerprint,
                DisplayName = signature.DisplayName,
                ExceptionType = signature.ExceptionType,
                Count = Count,
                FirstSeen = FirstSeen,
                LastSeen = LastSeen,
                AffectedServices = _services.Order().ToList(),
                AffectedHosts = _hosts.Order().ToList(),
                RelatedCorrelationIds = _correlationIds.ToList(),
                Examples = Records.Take(5).ToList(),
                Trend = trend,
            };
        }
    }
}
