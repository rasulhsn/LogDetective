using LogDetective.Application.Common;
using LogDetective.Domain.Correlation;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Correlation;

public sealed record CorrelationOptions
{
    /// <summary>Extra attribute keys the user mapped as identifiers (section 16.2).</summary>
    public IReadOnlyList<string> AdditionalIdentifierFields { get; init; } = [];

    /// <summary>Time window used for heuristic related-record suggestions.</summary>
    public TimeSpan HeuristicWindow { get; init; } = TimeSpan.FromSeconds(5);

    public int MaxHeuristicMatches { get; init; } = 200;
}

/// <summary>
/// Matches records to identifiers using the priority of section 16.1 and builds timelines.
/// Heuristic relations are always labelled as such and never reported as confirmed.
/// </summary>
public sealed class CorrelationEngine(CorrelationOptions options)
{
    public CorrelationEngine() : this(new CorrelationOptions())
    {
    }

    public CorrelationOptions Options { get; } = options;

    /// <summary>Returns how <paramref name="entry"/> matches <paramref name="identifier"/>, or null.</summary>
    public CorrelationMatch? Match(LogEntry entry, string identifier)
    {
        var normalized = IdentifierNormalizer.Normalize(identifier);
        if (normalized is null)
        {
            return null;
        }

        if (Equal(entry.TraceId, normalized))
        {
            return new CorrelationMatch(entry, CorrelationMatchKind.ExactTraceId, WellKnownFields.TraceId);
        }

        if (Equal(entry.CorrelationId, normalized))
        {
            return new CorrelationMatch(entry, CorrelationMatchKind.ExactCorrelationId, WellKnownFields.CorrelationId);
        }

        if (Equal(entry.SpanId, normalized))
        {
            return new CorrelationMatch(entry, CorrelationMatchKind.ExactSpanId, WellKnownFields.SpanId);
        }

        foreach (var field in FieldAliases.IdentifierFields.Concat(Options.AdditionalIdentifierFields))
        {
            if (entry.Attributes.TryGetValue(field, out var value) && Equal(value?.ToString(), normalized))
            {
                return new CorrelationMatch(entry, CorrelationMatchKind.ConfiguredMapping, field);
            }
        }

        return null;
    }

    public bool IsMatch(LogEntry entry, string identifier) => Match(entry, identifier) is not null;

    /// <summary>
    /// Finds records related to <paramref name="anchor"/>: exact matches on any of its identifiers, then
    /// heuristic neighbours (same service or host within the configured window), labelled as heuristic.
    /// </summary>
    public IReadOnlyList<CorrelationMatch> FindRelated(LogEntry anchor, IEnumerable<LogEntry> candidates)
    {
        var identifiers = new[] { anchor.TraceId, anchor.CorrelationId, anchor.SpanId }
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .ToArray();

        var exact = new List<CorrelationMatch>();
        var heuristic = new List<CorrelationMatch>();
        foreach (var candidate in candidates)
        {
            if (ReferenceEquals(candidate, anchor) || candidate.RecordId == anchor.RecordId && candidate.SourceId == anchor.SourceId)
            {
                continue;
            }

            CorrelationMatch? match = null;
            foreach (var id in identifiers)
            {
                match = Match(candidate, id);
                if (match is not null)
                {
                    break;
                }
            }

            if (match is not null)
            {
                exact.Add(match);
            }
            else if (heuristic.Count < Options.MaxHeuristicMatches && IsHeuristicNeighbour(anchor, candidate))
            {
                heuristic.Add(new CorrelationMatch(candidate, CorrelationMatchKind.Heuristic, "time+service"));
            }
        }

        return [.. exact, .. heuristic];
    }

    public static CorrelationTimeline BuildTimeline(IEnumerable<CorrelationMatch> matches)
    {
        var dated = new List<CorrelationMatch>();
        var undated = new List<CorrelationMatch>();
        foreach (var match in matches)
        {
            (match.Entry.Timestamp is null ? undated : dated).Add(match);
        }

        // Stable ordering: UTC time, then source, then record id. Undated records are never assigned a time.
        dated.Sort((a, b) =>
        {
            var byTime = a.Entry.Timestamp!.Value.UtcTicks.CompareTo(b.Entry.Timestamp!.Value.UtcTicks);
            if (byTime != 0)
            {
                return byTime;
            }

            var bySource = string.CompareOrdinal(a.Entry.SourceId, b.Entry.SourceId);
            return bySource != 0 ? bySource : string.CompareOrdinal(a.Entry.RecordId, b.Entry.RecordId);
        });

        var services = dated.Concat(undated)
            .GroupBy(m => m.Entry.ServiceName ?? "(unknown service)")
            .Select(g => new ServiceSummary(
                g.Key,
                g.Count(),
                g.Min(m => m.Entry.Timestamp),
                g.Max(m => m.Entry.Timestamp)))
            .OrderBy(s => s.FirstSeen ?? DateTimeOffset.MaxValue)
            .ToList();

        return new CorrelationTimeline(dated, undated, services);
    }

    private bool IsHeuristicNeighbour(LogEntry anchor, LogEntry candidate)
    {
        if (anchor.Timestamp is null || candidate.Timestamp is null)
        {
            return false;
        }

        var sameOrigin =
            (anchor.ServiceName is not null && anchor.ServiceName == candidate.ServiceName) ||
            (anchor.HostName is not null && anchor.HostName == candidate.HostName) ||
            anchor.SourceId == candidate.SourceId;

        return sameOrigin && (candidate.Timestamp.Value - anchor.Timestamp.Value).Duration() <= Options.HeuristicWindow;
    }

    private static bool Equal(string? value, string normalizedIdentifier) =>
        value is not null && IdentifierNormalizer.Normalize(value) == normalizedIdentifier;
}

public sealed record CorrelationTimeline(
    IReadOnlyList<CorrelationMatch> Dated,
    IReadOnlyList<CorrelationMatch> Undated,
    IReadOnlyList<ServiceSummary> Services);

public sealed record ServiceSummary(string ServiceName, int Count, DateTimeOffset? FirstSeen, DateTimeOffset? LastSeen);
