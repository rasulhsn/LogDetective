namespace LogDetective.Application.Visualization;

/// <summary>A position in a unit cube centred on the origin. Two-dimensional views ignore Z.</summary>
public readonly record struct GraphPoint(double X, double Y, double Z);

/// <summary>Places the nodes of a graph. Every layout is deterministic, so a map looks the same each time.</summary>
public sealed record GraphLayout(string Id, string Name, Func<ServiceMap, IReadOnlyList<GraphPoint>> Arrange)
{
    private const int Iterations = 300;

    /// <summary>Above this size the force layout, whose cost grows with the square, is replaced by circles.</summary>
    private const int MaxForceNodes = 400;

    public static readonly IReadOnlyList<GraphLayout> All =
    [
        new("layered", "Layers (callers left)", Layered),
        new("force", "Clusters", Force),
        new("circle", "Circle", Circle),
    ];

    public static GraphLayout Find(string? id) => All.FirstOrDefault(l => l.Id == id) ?? All[0];

    /// <summary>Longest distance from an entry point decides the column. Edges that close a circle are ignored for that.</summary>
    private static IReadOnlyList<GraphPoint> Layered(ServiceMap map)
    {
        var next = map.Edges.Where(e => e.From != e.To).ToLookup(e => e.From, e => e.To);
        var layer = new int[map.Nodes.Count];
        var state = new byte[map.Nodes.Count];
        var order = new List<int>();
        var back = new HashSet<(int, int)>();
        var hasCaller = map.Edges.Select(e => e.To).ToHashSet();
        foreach (var root in Enumerable.Range(0, map.Nodes.Count).OrderBy(n => hasCaller.Contains(n)))
        {
            Visit(root);
        }

        order.Reverse();
        foreach (var node in order)
        {
            foreach (var to in next[node].Where(to => !back.Contains((node, to))))
            {
                layer[to] = Math.Max(layer[to], layer[node] + 1);
            }
        }

        var columns = Enumerable.Range(0, map.Nodes.Count).GroupBy(n => layer[n]).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        var position = new double[map.Nodes.Count];
        foreach (var column in columns)
        {
            // Nodes go near the average position of their callers, which avoids most crossings.
            var ordered = column.OrderBy(n => map.Edges.Where(e => e.To == n && layer[e.From] < layer[n]).Select(e => position[e.From]).DefaultIfEmpty(0).Average())
                .ThenBy(n => map.Nodes[n].Name, StringComparer.OrdinalIgnoreCase).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                position[ordered[i]] = Spread(i, ordered.Count);
            }
        }

        return Enumerable.Range(0, map.Nodes.Count).Select(n => new GraphPoint(Spread(layer[n], columns.Count), position[n], ((n * 0.382) % 1 - 0.5) * 0.6)).ToList();

        void Visit(int root)
        {
            var stack = new Stack<(int Node, IEnumerator<int> Next)>();
            Enter(root);
            while (stack.TryPeek(out var top))
            {
                if (!top.Next.MoveNext())
                {
                    state[top.Node] = 2;
                    order.Add(top.Node);
                    stack.Pop();
                }
                else if (state[top.Next.Current] == 1)
                {
                    back.Add((top.Node, top.Next.Current));
                }
                else
                {
                    Enter(top.Next.Current);
                }
            }

            void Enter(int node)
            {
                if (state[node] == 0)
                {
                    state[node] = 1;
                    stack.Push((node, next[node].Distinct().GetEnumerator()));
                }
            }
        }
    }

    private static IReadOnlyList<GraphPoint> Circle(ServiceMap map) => Enumerable.Range(0, map.Nodes.Count).Select(i =>
    {
        var angle = (2 * Math.PI * i / Math.Max(1, map.Nodes.Count)) - (Math.PI / 2);
        return new GraphPoint(Math.Cos(angle) / 2, Math.Sin(angle) / 2, map.Nodes.Count > 12 ? (i % 3 - 1) * 0.3 : 0);
    }).ToList();

    /// <summary>Fruchterman-Reingold in three dimensions, starting from fixed positions on a sphere.</summary>
    private static IReadOnlyList<GraphPoint> Force(ServiceMap map)
    {
        var n = map.Nodes.Count;
        if (n > MaxForceNodes)
        {
            return Circle(map);
        }

        var p = Enumerable.Range(0, n).Select(i =>
        {
            var z = n == 1 ? 0 : 1 - (2.0 * i / (n - 1));
            var r = Math.Sqrt(Math.Max(0, 1 - (z * z)));
            var a = i * Math.PI * (3 - Math.Sqrt(5));
            return new[] { r * Math.Cos(a), r * Math.Sin(a), z };
        }).ToArray();
        var ideal = 1.2 / Math.Cbrt(Math.Max(1, n));
        for (var step = 0; step < Iterations; step++)
        {
            var move = Enumerable.Range(0, n).Select(_ => new double[3]).ToArray();
            for (var a = 0; a < n; a++)
            {
                for (var b = a + 1; b < n; b++)
                {
                    Apply(a, b, distance => ideal * ideal / distance);
                }
            }

            foreach (var edge in map.Edges.Where(e => e.From != e.To))
            {
                Apply(edge.From, edge.To, distance => -distance * distance / ideal);
            }

            var heat = 0.1 * (1 - ((double)step / Iterations));
            for (var i = 0; i < n; i++)
            {
                var length = Math.Sqrt((move[i][0] * move[i][0]) + (move[i][1] * move[i][1]) + (move[i][2] * move[i][2]));
                for (var k = 0; k < 3 && length > 0; k++)
                {
                    p[i][k] += move[i][k] / length * Math.Min(length, heat);
                }
            }

            void Apply(int a, int b, Func<double, double> force)
            {
                var d = new[] { p[a][0] - p[b][0], p[a][1] - p[b][1], p[a][2] - p[b][2] };
                var distance = Math.Max(0.01, Math.Sqrt((d[0] * d[0]) + (d[1] * d[1]) + (d[2] * d[2])));
                var f = force(distance) / distance;
                for (var k = 0; k < 3; k++)
                {
                    move[a][k] += d[k] * f;
                    move[b][k] -= d[k] * f;
                }
            }
        }

        // Fit into the unit cube.
        var scale = new double[3];
        var center = new double[3];
        for (var k = 0; k < 3; k++)
        {
            var values = p.Select(v => v[k]).DefaultIfEmpty(0).ToArray();
            center[k] = (values.Max() + values.Min()) / 2;
            scale[k] = values.Max() - values.Min();
        }

        var size = Math.Max(1e-9, scale.Max());
        return p.Select(v => new GraphPoint((v[0] - center[0]) / size, (v[1] - center[1]) / size, (v[2] - center[2]) / size)).ToList();
    }

    private static double Spread(int index, int count) => count <= 1 ? 0 : ((double)index / (count - 1)) - 0.5;
}
