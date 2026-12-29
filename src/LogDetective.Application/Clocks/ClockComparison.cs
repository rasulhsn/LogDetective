using LogDetective.Application.Fields;
using LogDetective.Application.Relationships;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;

namespace LogDetective.Application.Clocks;

/// <summary>One record at its original and at its corrected time.</summary>
public sealed record ClockComparisonEvent(LogEntry Entry, DateTimeOffset Original, DateTimeOffset Corrected);

public sealed record ClockComparisonLane(string Origin, TimeSpan Correction, IReadOnlyList<ClockComparisonEvent> Events);

/// <summary>The records of one transaction with and without corrections.</summary>
public sealed record ClockComparison(string TransactionId, IReadOnlyList<ClockComparisonLane> Lanes, DateTimeOffset Start, DateTimeOffset End)
{
    public static readonly ClockComparison Empty = new(string.Empty, [], default, default);

    /// <summary>Lanes are in the order in which the clocks first appear in the corrected timeline.</summary>
    public static ClockComparison Build(Transaction transaction, ClockGrouping grouping, IReadOnlyDictionary<string, string> sourceNames, RecordClock clock)
    {
        var origin = new ClockOrigin(grouping, sourceNames);
        var lanes = transaction.Confirmed.Where(m => m.Entry.Timestamp is not null)
            .Select(m => (Origin: origin.Of(m.Entry), Event: new ClockComparisonEvent(m.Entry, m.Entry.Timestamp!.Value, clock.TimeOf(m.Entry)!.Value)))
            .GroupBy(e => e.Origin, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ClockComparisonLane(g.Key, g.First().Event.Corrected - g.First().Event.Original, g.Select(e => e.Event).OrderBy(e => e.Original).ToList()))
            .OrderBy(l => l.Events.Min(e => e.Corrected)).ThenBy(l => l.Origin, StringComparer.OrdinalIgnoreCase).ToList();
        var times = lanes.SelectMany(l => l.Events).SelectMany(e => new[] { e.Original, e.Corrected }).ToList();
        return times.Count == 0 ? Empty : new ClockComparison(transaction.Id, lanes, times.Min(), times.Max());
    }

    /// <summary>Transactions in which a clock appears together with others, those with most records first.</summary>
    public static IReadOnlyList<Transaction> Examples(ClockAnalysis analysis, string clock, ClockGrouping grouping, IReadOnlyDictionary<string, string> sourceNames, int count)
    {
        var origin = new ClockOrigin(grouping, sourceNames);
        return analysis.Transactions.Where(t =>
            {
                var names = t.Confirmed.Where(m => m.Entry.Timestamp is not null).Select(m => origin.Of(m.Entry)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return names.Count > 1 && names.Contains(clock);
            })
            .OrderByDescending(t => t.Confirmed.Count).ThenBy(t => t.Id, StringComparer.Ordinal).Take(count).ToList();
    }
}
