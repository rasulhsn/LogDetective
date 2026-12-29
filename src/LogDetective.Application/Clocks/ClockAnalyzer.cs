using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Relationships;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;

namespace LogDetective.Application.Clocks;

/// <summary>
/// Compares the clocks behind a set of records. It reads original timestamps only, whatever corrections are in use, so a
/// suggested correction always replaces an earlier one and is never added to it.
/// </summary>
public sealed class ClockAnalyzer(RelationshipEngine relationships, RecordExpressions expressions, ClockAnalysisOptions options)
{
    public ClockAnalysisOptions Options => options;

    /// <param name="sourceNames">Source names by id.</param>
    public ClockAnalysis Analyze(
        IReadOnlyCollection<LogEntry> entries, IReadOnlyList<CorrelationRule> rules, RelationshipSettings relationshipSettings, ClockSettings settings,
        IReadOnlyDictionary<string, string> sourceNames, CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return ClockAnalysis.Empty;
        }

        var notes = new List<string>();
        var origin = new ClockOrigin(settings.Grouping, sourceNames);
        var transactions = relationships.Analyze(entries, rules, relationshipSettings with { UseClockCorrections = false }, sourceNames, cancellationToken).Transactions;
        var facts = new ClockFactCollector(options, origin).Collect(entries, cancellationToken).ToDictionary(f => f.Origin, StringComparer.OrdinalIgnoreCase);
        var collector = new ClockSampleCollector(settings, rules, expressions, origin, sourceNames, notes);
        var samples = collector.Collect(transactions, entries, cancellationToken);
        if (collector.Ambiguous > 0)
        {
            notes.Add($"{collector.Ambiguous:N0} requests or messages were not used, because the records do not say who sent them to whom.");
        }

        var estimator = new ClockPairEstimator(options);
        var pairs = samples.Select(s => string.Compare(s.From, s.To, StringComparison.OrdinalIgnoreCase) <= 0 ? s : s.Reversed())
            .GroupBy(s => (From: s.From.ToUpperInvariant(), To: s.To.ToUpperInvariant()))
            .OrderBy(g => g.Key.From, StringComparer.Ordinal).ThenBy(g => g.Key.To, StringComparer.Ordinal)
            .Select(g =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var list = g.ToList();
                return estimator.Estimate(list, PrecisionOf(list[0].From), PrecisionOf(list[0].To));
            }).ToList();

        var names = facts.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (settings.Reference is { } chosen && !facts.ContainsKey(chosen))
        {
            notes.Add($"The chosen reference '{chosen}' has no records here. Another clock was chosen.");
        }

        var positions = new ClockNetwork(pairs).Resolve(names, settings.Reference, options.Tolerance);
        var clocks = positions.Select(p => ToResult(p, pairs, facts[p.Origin])).ToList();
        var affected = CountAffected(transactions, clocks, origin, out var total);
        clocks = clocks.Select(c => c with { AffectedTransactions = affected.GetValueOrDefault(c.Origin) }).ToList();
        return new ClockAnalysis(clocks, pairs, new ClockFindingWriter(options).Write(clocks, pairs), transactions, total,
            samples.Where(s => s.Contradiction is not null).GroupBy(s => s.Contradiction!.Value).ToDictionary(g => g.Key, g => g.Count()), notes);

        // Fine units need no allowance; it would only widen every range by a rounding error.
        TimeSpan PrecisionOf(string name) => facts[name].Precision is { } unit && unit > TimeSpan.FromMilliseconds(1) / 1000 ? unit : TimeSpan.Zero;
    }

    private ClockResult ToResult(ClockNetwork.Position position, IReadOnlyList<ClockPair> pairs, ClockFacts facts)
    {
        var isReference = position.Path.Count == 0;
        var own = pairs.Where(p => Same(p.From, position.Origin) || Same(p.To, position.Origin)).ToList();
        var certain = position.Lower > options.Tolerance || position.Upper < -options.Tolerance;
        var isConstant = position.Path.All(p => p.Model == ClockModel.Constant);
        return new ClockResult
        {
            Origin = position.Origin, Group = position.Group, Reference = position.Reference, Facts = facts, Path = position.Path,
            Estimate = position.Estimate, Lower = position.Lower, Upper = position.Upper, IsOffsetCertain = certain,
            Samples = isReference ? own.Sum(p => p.Samples) : position.Path.Min(p => p.Samples),
            Rejected = isReference ? own.Sum(p => p.Rejected) : position.Path.Sum(p => p.Rejected),
            Evidence = position.Evidence,
            SuggestedCorrection = certain && isConstant && position.Evidence >= ClockEvidence.Moderate && position.Estimate is { } estimate
                ? -(ClockTimeZone.Nearest(estimate, position.Lower, position.Upper, options) is { } zone && zone >= position.Lower && zone <= position.Upper ? zone : Rounded(estimate))
                : null,
        };
    }

    /// <summary>A suggestion with more digits than a user can judge would only look exact.</summary>
    private static TimeSpan Rounded(TimeSpan value) => value.Duration() >= TimeSpan.FromMilliseconds(10) ? TimeSpan.FromMilliseconds(Math.Round(value.TotalMilliseconds)) : value;

    private static Dictionary<string, int> CountAffected(IReadOnlyList<Transaction> transactions, IReadOnlyList<ClockResult> clocks, ClockOrigin origin, out int total)
    {
        var wrong = clocks.Where(c => c.IsOffsetCertain).Select(c => c.Origin).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        total = 0;
        if (wrong.Count == 0)
        {
            return counts;
        }

        foreach (var transaction in transactions)
        {
            var members = transaction.Confirmed.Select(m => origin.Of(m.Entry)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (members.Count < 2 || !members.Overlaps(wrong))
            {
                continue;
            }

            total++;
            foreach (var member in members.Where(wrong.Contains))
            {
                counts[member] = counts.GetValueOrDefault(member) + 1;
            }
        }

        return counts;
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}

internal static class ClockTimeZone
{
    /// <summary>The whole time zone difference that explains an offset, or null.</summary>
    public static TimeSpan? Nearest(TimeSpan? estimate, TimeSpan? lower, TimeSpan? upper, ClockAnalysisOptions options)
    {
        // With one limit the shortest delay is part of the value, which the tolerance allows for.
        if ((estimate ?? (upper < TimeSpan.Zero ? upper : lower)) is not { } offset)
        {
            return null;
        }

        var steps = Math.Round(offset / options.TimeZoneStep);
        var zone = options.TimeZoneStep * steps;
        return zone.Duration() >= options.SmallestTimeZoneOffset && (offset - zone).Duration() <= options.TimeZoneTolerance ? zone : null;
    }
}
