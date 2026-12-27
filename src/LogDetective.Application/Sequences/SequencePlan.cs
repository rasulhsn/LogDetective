namespace LogDetective.Application.Sequences;

/// <summary>A pattern ready for evaluation. It knows nothing about how events are recognised or where they come from.</summary>
public sealed class SequencePlan
{
    public SequencePlan(IReadOnlyList<SequenceNode> nodes)
    {
        Nodes = nodes;
        var events = new List<EventNode>();
        var predecessors = new List<IReadOnlyList<SequenceNode>>();
        Collect(nodes, []);
        Events = events;
        Predecessors = predecessors;

        void Collect(IReadOnlyList<SequenceNode> list, IReadOnlyList<SequenceNode> before)
        {
            for (var i = 0; i < list.Count; i++)
            {
                IReadOnlyList<SequenceNode> earlier = [.. before, .. list.Take(i)];
                switch (list[i])
                {
                    case EventNode e:
                        if (e.Index != events.Count)
                        {
                            throw new ArgumentException("Events must be numbered in the order in which they appear.");
                        }

                        events.Add(e);
                        predecessors.Add(earlier);
                        break;
                    case BranchNode branch:
                        foreach (var b in branch.Branches)
                        {
                            Collect(b, earlier);
                        }

                        break;
                }
            }
        }
    }

    public IReadOnlyList<SequenceNode> Nodes { get; }

    public IReadOnlyList<EventNode> Events { get; }

    /// <summary>For each event, the nodes that come before it.</summary>
    public IReadOnlyList<IReadOnlyList<SequenceNode>> Predecessors { get; }

    public TimeSpan? Within { get; init; }

    public TimeSpan Tolerance { get; init; }

    public bool Overlapping { get; init; }

    public bool Strict { get; init; }
}

public abstract record SequenceNode;

public enum EventRole
{
    Required = 0,
    Optional = 1,
    Forbidden = 2,
}

public sealed record EventNode(int Index, string Name) : SequenceNode
{
    public EventRole Role { get; init; }

    public int MinCount { get; init; } = 1;

    public int MaxCount { get; init; } = 1;

    public TimeSpan? Within { get; init; }
}

/// <param name="RequiresAll">True: every branch must happen. False: one branch must happen.</param>
public sealed record BranchNode(bool RequiresAll, IReadOnlyList<IReadOnlyList<SequenceNode>> Branches) : SequenceNode;
