using LogDetective.Application.Relationships;
using LogDetective.Application.Tracing;
using LogDetective.Domain.Relationships;

namespace LogDetective.Application.Visualization;

/// <summary>A service, or a group of services that is shown as one.</summary>
public sealed record ServiceNode(string Name, long Records, long Errors, IReadOnlyList<string> Members)
{
    /// <summary>95th percentile of known span durations. Null when the logs contain none.</summary>
    public TimeSpan? Latency { get; init; }

    public double ErrorRate => Records == 0 ? 0 : (double)Errors / Records;
}

public sealed record ServiceEdge(int From, int To, RelationshipKind Kind, long Calls, long Errors)
{
    public TimeSpan? Latency { get; init; }

    /// <summary>Transactions in which the dependency was seen, for navigation.</summary>
    public IReadOnlyList<string> Transactions { get; init; } = [];
}

/// <summary>Services and their dependencies, independent of how they are drawn.</summary>
public sealed record ServiceMap(IReadOnlyList<ServiceNode> Nodes, IReadOnlyList<ServiceEdge> Edges)
{
    public static readonly ServiceMap Empty = new([], []);

    /// <summary>Nodes that lie on a path through the given node, in either direction.</summary>
    public IReadOnlySet<int> PathsThrough(int node)
    {
        var result = new HashSet<int> { node };
        Walk(e => e.From, e => e.To);
        Walk(e => e.To, e => e.From);
        return result;

        void Walk(Func<ServiceEdge, int> from, Func<ServiceEdge, int> to)
        {
            var next = Edges.ToLookup(from, to);
            var seen = new HashSet<int> { node };
            var queue = new Queue<int>([node]);
            while (queue.TryDequeue(out var current))
            {
                foreach (var other in next[current].Where(seen.Add))
                {
                    result.Add(other);
                    queue.Enqueue(other);
                }
            }
        }
    }
}

public static class ServiceMapBuilder
{
    private const int MaxTransactionsPerEdge = 100;

    /// <param name="groups">Group name by service. Services of a group become one node.</param>
    /// <param name="includeInferred">Adds dependencies that only follow from the order of records.</param>
    public static ServiceMap Build(
        IEnumerable<Transaction> transactions, IReadOnlyDictionary<string, string> groups, bool includeInferred, CancellationToken cancellationToken)
    {
        var nodes = new List<NodeStats>();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var edges = new Dictionary<(int, int, RelationshipKind), EdgeStats>();
        foreach (var transaction in transactions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var member in transaction.Confirmed)
            {
                var node = nodes[Node(member.Entry.ServiceName ?? member.Entry.SourceId)];
                node.Records++;
                node.Errors += TraceBuilder.IsError(member.Entry) ? 1 : 0;
            }

            var trace = TraceBuilder.Build(transaction);
            foreach (var span in trace.Rows.Where(r => !r.IsGroup))
            {
                var parent = Node(span.Service);
                if (span.IsDurationKnown)
                {
                    nodes[parent].Durations.Add(span.Duration);
                }

                foreach (var child in span.Children)
                {
                    Edge(parent, Node(child.Service), RelationshipKind.Confirmed, child.HasError, child.IsDurationKnown ? child.Duration : null, transaction.Id);
                }
            }

            if (!includeInferred)
            {
                continue;
            }

            foreach (var message in SequenceDiagramBuilder.Build(transaction, trace) is var diagram
                         ? diagram.Messages.Where(m => m.Certainty == RelationshipKind.Inferred && m.From != m.To) : [])
            {
                Edge(Node(diagram.Participants[message.From]), Node(diagram.Participants[message.To]), RelationshipKind.Inferred, message.HasError, null, transaction.Id);
            }
        }

        return new ServiceMap(
            nodes.Select(n => new ServiceNode(n.Name, n.Records, n.Errors, n.Members.Order(StringComparer.OrdinalIgnoreCase).ToList()) { Latency = Statistics.Percentile(n.Durations, 95) }).ToList(),
            // A dependency that is confirmed somewhere is not listed again as a guess.
            edges.Where(e => e.Key.Item3 == RelationshipKind.Confirmed || !edges.ContainsKey((e.Key.Item1, e.Key.Item2, RelationshipKind.Confirmed)))
                .Select(e => new ServiceEdge(e.Key.Item1, e.Key.Item2, e.Key.Item3, e.Value.Calls, e.Value.Errors)
                {
                    Latency = Statistics.Percentile(e.Value.Durations, 95), Transactions = [.. e.Value.Transactions],
                })
                .OrderBy(e => e.From).ThenBy(e => e.To).ToList());

        int Node(string service)
        {
            var name = groups.GetValueOrDefault(service, service);
            if (!index.TryGetValue(name, out var i))
            {
                index[name] = i = nodes.Count;
                nodes.Add(new NodeStats(name));
            }

            nodes[i].Members.Add(service);
            return i;
        }

        void Edge(int from, int to, RelationshipKind kind, bool failed, TimeSpan? duration, string transaction)
        {
            if (from == to)
            {
                return;
            }

            if (!edges.TryGetValue((from, to, kind), out var edge))
            {
                edges[(from, to, kind)] = edge = new EdgeStats();
            }

            edge.Calls++;
            edge.Errors += failed ? 1 : 0;
            if (duration is { } d)
            {
                edge.Durations.Add(d);
            }

            if (edge.Transactions.Count < MaxTransactionsPerEdge)
            {
                edge.Transactions.Add(transaction);
            }
        }
    }

    private sealed class NodeStats(string name)
    {
        public string Name => name;

        public long Records { get; set; }

        public long Errors { get; set; }

        public HashSet<string> Members { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<TimeSpan> Durations { get; } = [];
    }

    private sealed class EdgeStats
    {
        public long Calls { get; set; }

        public long Errors { get; set; }

        public List<TimeSpan> Durations { get; } = [];

        public HashSet<string> Transactions { get; } = [];
    }
}

internal static class Statistics
{
    /// <summary>Nearest-rank percentile, or null without values.</summary>
    public static TimeSpan? Percentile(IReadOnlyCollection<TimeSpan> values, double percent)
    {
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.Order().ToArray();
        return sorted[Math.Clamp((int)Math.Ceiling(percent / 100 * sorted.Length) - 1, 0, sorted.Length - 1)];
    }
}
