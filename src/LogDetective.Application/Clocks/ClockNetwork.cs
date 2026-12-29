namespace LogDetective.Application.Clocks;

/// <summary>
/// Compares every clock with one reference per group, over other clocks where two have no records in common. Clocks
/// without any connection stay in groups of their own.
/// </summary>
internal sealed class ClockNetwork
{
    private readonly Dictionary<string, List<ClockPair>> _edges = new(StringComparer.OrdinalIgnoreCase);

    public ClockNetwork(IEnumerable<ClockPair> pairs)
    {
        foreach (var pair in pairs.Where(p => p.Lower is not null || p.Upper is not null))
        {
            (_edges.TryGetValue(pair.From, out var from) ? from : _edges[pair.From] = []).Add(pair);
            (_edges.TryGetValue(pair.To, out var to) ? to : _edges[pair.To] = []).Add(pair.Reversed());
        }
    }

    /// <summary>The position of a clock relative to the reference.</summary>
    public sealed record Position(string Origin, int Group, string Reference, IReadOnlyList<ClockPair> Path)
    {
        public TimeSpan? Estimate => Sum(p => p.Estimate);

        public TimeSpan? Lower => Sum(p => p.Lower);

        public TimeSpan? Upper => Sum(p => p.Upper);

        /// <summary>A chain is as strong as its weakest link.</summary>
        public ClockEvidence Evidence => Path.Count == 0 ? ClockEvidence.Insufficient : Path.Min(p => p.Evidence);

        private TimeSpan? Sum(Func<ClockPair, TimeSpan?> read)
        {
            var total = TimeSpan.Zero;
            foreach (var pair in Path)
            {
                if (read(pair) is not { } value)
                {
                    return null;
                }

                total += value;
            }

            return Path.Count == 0 ? null : total;
        }
    }

    /// <param name="origins">Every clock, in order of name.</param>
    /// <param name="chosen">The reference that the user chose, or null.</param>
    public IReadOnlyList<Position> Resolve(IReadOnlyList<string> origins, string? chosen, TimeSpan tolerance)
    {
        var result = new List<Position>();
        var open = new HashSet<string>(origins, StringComparer.OrdinalIgnoreCase);
        var group = 0;

        // The group of the chosen reference comes first, then the others by size.
        var groups = new List<List<string>>();
        foreach (var origin in origins.OrderByDescending(o => o.Equals(chosen, StringComparison.OrdinalIgnoreCase)))
        {
            if (open.Contains(origin))
            {
                var members = Paths(origin).Keys.Order(StringComparer.OrdinalIgnoreCase).ToList();
                open.ExceptWith(members);
                groups.Add(members);
            }
        }

        foreach (var members in groups.OrderByDescending(g => g.Contains(chosen ?? string.Empty, StringComparer.OrdinalIgnoreCase)).ThenByDescending(g => g.Count).ThenBy(g => g[0], StringComparer.OrdinalIgnoreCase))
        {
            var reference = members.FirstOrDefault(m => m.Equals(chosen, StringComparison.OrdinalIgnoreCase)) ?? Choose(members, tolerance);
            var paths = Paths(reference);
            result.AddRange(members.Select(m => new Position(m, group, reference, paths[m])));
            group++;
        }

        return result;
    }

    /// <summary>
    /// The clock that agrees with most others; among equals the one with the most samples. The majority is not proven to
    /// be right, but it explains the records with the fewest wrong clocks.
    /// </summary>
    private string Choose(List<string> members, TimeSpan tolerance) => members
        .Select(m => (Name: m, Different: Paths(m).Count(p => new Position(p.Key, 0, m, p.Value) is var o && (o.Lower > tolerance || o.Upper < -tolerance)),
            Samples: _edges.GetValueOrDefault(m, []).Sum(p => p.Samples)))
        .OrderBy(c => c.Different).ThenByDescending(c => c.Samples).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
        .First().Name;

    /// <summary>The best supported chain to every reachable clock: fewest one-sided comparisons, then best evidence, then shortest.</summary>
    private Dictionary<string, IReadOnlyList<ClockPair>> Paths(string start)
    {
        var done = new Dictionary<string, IReadOnlyList<ClockPair>>(StringComparer.OrdinalIgnoreCase);
        var queue = new PriorityQueue<(string Name, IReadOnlyList<ClockPair> Path, int Cost), (int, string)>();
        queue.Enqueue((start, [], 0), (0, start));
        while (queue.TryDequeue(out var current, out _))
        {
            if (!done.TryAdd(current.Name, current.Path))
            {
                continue;
            }

            foreach (var pair in _edges.GetValueOrDefault(current.Name, []).Where(p => !done.ContainsKey(p.To)))
            {
                var cost = current.Cost + (pair.Estimate is null ? 1000 : 0) + (10 * (ClockEvidence.Strong - pair.Evidence)) + 1;
                queue.Enqueue((pair.To, [.. current.Path, pair], cost), (cost, pair.To));
            }
        }

        return done;
    }
}
