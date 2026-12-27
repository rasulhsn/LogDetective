using LogDetective.Application.Fields;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Sequences;

/// <summary>An event of one group. Bit i of <paramref name="Steps"/> is set when it matches step i.</summary>
public readonly record struct SequenceInput(DateTimeOffset Timestamp, ulong Steps, LogEntry Entry);

/// <summary>The period covered by the searched records, used to tell "missing" from "not known yet".</summary>
public readonly record struct ObservedPeriod(DateTimeOffset Start, DateTimeOffset End);

/// <summary>
/// Matches the events of one group against a pattern. Deterministic: the same events always give the same result,
/// in whatever order they arrive.
/// </summary>
/// <remarks>
/// Events are taken in time order. Each one goes to the oldest open sequence that is waiting for it; otherwise to one
/// that can still use it although an earlier step is missing; otherwise it is a duplicate. An event after the time
/// limit does not extend a sequence: it is reported as late.
/// </remarks>
public static class SequenceEvaluator
{
    public const int MaxSteps = 64;

    /// <summary>Sequences of one group that can wait for events at the same time.</summary>
    private const int MaxOpen = 1_000;

    public static IReadOnlyList<SequenceMatch> Evaluate(
        SequencePlan plan, IReadOnlyList<object?> key, IEnumerable<SequenceInput> events, ObservedPeriod period)
    {
        var open = new List<Instance>();
        var all = new List<Instance>();
        foreach (var e in events.OrderBy(e => e.Timestamp).ThenBy(e => e.Entry.SourceId, StringComparer.Ordinal).ThenBy(e => e.Entry.RecordId, StringComparer.Ordinal))
        {
            open.RemoveAll(i => i.IsExpiredAt(e.Timestamp));
            if (e.Steps == 0)
            {
                // Only collected in strict mode.
                open.LastOrDefault()?.Unexpected.Add(e);
                continue;
            }

            if (Assign(plan, open, all, e) is { } started)
            {
                // Finished sequences no longer accept events once the next one has begun; this also bounds the search.
                open.RemoveAll(i => i.IsSatisfied);
                if (open.Count >= MaxOpen)
                {
                    open.RemoveAt(0);
                }

                open.Add(started);
                all.Add(started);
            }
        }

        return all.Select(i => i.ToMatch(key, period)).ToList();
    }

    /// <summary>Gives the event to a sequence, or returns a new sequence that starts with it.</summary>
    private static Instance? Assign(SequencePlan plan, List<Instance> open, List<Instance> all, SequenceInput e)
    {
        Instance? target = null;
        var step = -1;
        var best = Fit.None;
        var isForbiddenOnly = true;
        for (var s = 0; s < plan.Events.Count; s++)
        {
            if ((e.Steps & (1UL << s)) == 0)
            {
                continue;
            }

            if (plan.Events[s].Role == EventRole.Forbidden)
            {
                foreach (var instance in open.Where(i => i.IsForbiddenNow(s)))
                {
                    instance.Add(s, e);
                }

                continue;
            }

            isForbiddenOnly = false;
            foreach (var instance in open)
            {
                var fit = instance.FitOf(s);
                if (fit < best)
                {
                    (target, step, best) = (instance, s, fit);
                }
            }
        }

        if (isForbiddenOnly)
        {
            return null;
        }

        var first = FirstMatching(plan, e.Steps);
        var canStart = plan.Predecessors[first].All(n => n is EventNode { Role: not EventRole.Required });
        if (best == Fit.Duplicate && canStart && (plan.Overlapping || target!.IsSatisfied))
        {
            target = null; // the next sequence with the same identifier
        }

        if (target is not null)
        {
            target.Add(step, e);
            return null;
        }

        // A late event belongs to the sequence that was waiting for it, not to a new one.
        if (!canStart && all.LastOrDefault(i => i.Observed(first) == 0 && !i.IsSatisfied) is { } expired && !open.Contains(expired))
        {
            expired.Late.Add((first, e));
            return null;
        }

        var created = new Instance(plan, e.Timestamp);
        created.Add(first, e);
        return created;
    }

    private static int FirstMatching(SequencePlan plan, ulong steps)
    {
        for (var s = 0; s < plan.Events.Count; s++)
        {
            if ((steps & (1UL << s)) != 0 && plan.Events[s].Role != EventRole.Forbidden)
            {
                return s;
            }
        }

        return -1;
    }

    /// <summary>How well an event suits a sequence; lower is better.</summary>
    private enum Fit
    {
        Expected = 0,
        EarlierStepMissing = 1,
        Duplicate = 2,
        None = 3,
    }

    private sealed class Instance(SequencePlan plan, DateTimeOffset start)
    {
        private readonly List<SequenceEvent>[] _events = plan.Events.Select(_ => new List<SequenceEvent>()).ToArray();

        public List<(int Step, SequenceInput Event)> Late { get; } = [];

        public List<SequenceInput> Unexpected { get; } = [];

        public bool IsSatisfied => plan.Nodes.All(IsNodeSatisfied);

        public int Observed(int step) => _events[step].Count;

        public bool IsExpiredAt(DateTimeOffset time) => plan.Within is { } within && time - start > within + plan.Tolerance;

        public void Add(int step, SequenceInput e) => _events[step].Add(new SequenceEvent(e.Timestamp, e.Entry));

        public Fit FitOf(int step) =>
            _events[step].Count >= plan.Events[step].MaxCount ? Fit.Duplicate
            : plan.Predecessors[step].All(IsNodeSatisfied) ? Fit.Expected
            : Fit.EarlierStepMissing;

        /// <summary>A forbidden step applies after the steps before it and until a later step was observed.</summary>
        public bool IsForbiddenNow(int step) =>
            plan.Predecessors[step].All(IsNodeSatisfied) &&
            !plan.Events.Any(e => e.Index > step && e.Role != EventRole.Forbidden && _events[e.Index].Count > 0);

        private bool IsNodeSatisfied(SequenceNode node) => node switch
        {
            EventNode { Role: EventRole.Required } e => _events[e.Index].Count >= e.MinCount,
            EventNode => true,
            BranchNode { RequiresAll: true } b => b.Branches.All(x => x.All(IsNodeSatisfied)),
            BranchNode b => b.Branches.Any(x => x.All(IsNodeSatisfied) && (IsStarted(x) || !b.Branches.Any(IsStarted))),
            _ => true,
        };

        private bool IsStarted(IReadOnlyList<SequenceNode> nodes) => EventsIn(nodes).Any(e => e.Role != EventRole.Forbidden && _events[e.Index].Count > 0);

        private static IEnumerable<EventNode> EventsIn(IEnumerable<SequenceNode> nodes) => nodes.SelectMany(n => n switch
        {
            EventNode e => [e],
            BranchNode b => b.Branches.SelectMany(EventsIn),
            _ => Enumerable.Empty<EventNode>(),
        });

        public SequenceMatch ToMatch(IReadOnlyList<object?> key, ObservedPeriod period)
        {
            var issues = new List<SequenceIssue>();
            var lateSteps = Late.Select(l => l.Step).ToHashSet();
            var missing = new List<(string Name, int Index)>();
            CollectMissing(plan.Nodes, missing);
            var notObserved = missing.Where(m => !lateSteps.Contains(m.Index)).ToList();

            foreach (var (step, late) in Late)
            {
                issues.Add(new(SequenceIssueKind.TooLate, plan.Events[step].Name,
                    $"'{plan.Events[step].Name}' was observed {Format(late.Timestamp - start - plan.Within!.Value)} after the time limit."));
            }

            AddOrderIssues(issues);
            foreach (var e in plan.Events)
            {
                var count = _events[e.Index].Count;
                if (e.Role == EventRole.Forbidden && count > 0)
                {
                    issues.Add(new(SequenceIssueKind.Forbidden, e.Name, $"'{e.Name}' was observed but should not occur here."));
                }
                else if (e.Role != EventRole.Forbidden && count > e.MaxCount)
                {
                    issues.Add(new(SequenceIssueKind.Duplicate, e.Name, $"'{e.Name}' was observed {count} times; at most {e.MaxCount} expected."));
                }
            }

            if (Unexpected.Count > 0)
            {
                issues.Add(new(SequenceIssueKind.Unexpected, null, $"{Unexpected.Count} record(s) match no step of the pattern."));
            }

            foreach (var (name, _) in notObserved)
            {
                issues.Add(new(SequenceIssueKind.Missing, name, $"'{name}' was not observed in the searched records."));
            }

            var end = _events.SelectMany(e => e).Concat(Late.Select(l => new SequenceEvent(l.Event.Timestamp, l.Event.Entry))).Max(e => e.Timestamp);
            var undecided = notObserved.Count > 0 && plan.Within is { } within && AddBoundaryIssue(issues, notObserved, within, period);
            return new SequenceMatch
            {
                Key = key,
                Outcome = Decide(issues, notObserved.Count > 0, undecided),
                Steps = plan.Events.Select(e => new StepObservation(
                    e.Name, e.Role,
                    [.. _events[e.Index], .. Late.Where(l => l.Step == e.Index).Select(l => new SequenceEvent(l.Event.Timestamp, l.Event.Entry))],
                    notObserved.Any(m => m.Index == e.Index))).ToList(),
                Issues = issues,
                Missing = notObserved.Select(m => m.Name).ToList(),
                BrokenTransition = BrokenTransition(notObserved),
                Start = start,
                End = end,
            };
        }

        private static SequenceOutcome Decide(List<SequenceIssue> issues, bool isMissing, bool undecided)
        {
            bool Has(SequenceIssueKind kind) => issues.Exists(i => i.Kind == kind);
            return Has(SequenceIssueKind.Forbidden) || Has(SequenceIssueKind.Unexpected) ? SequenceOutcome.Violated
                : isMissing ? undecided ? SequenceOutcome.Open : SequenceOutcome.Incomplete
                : Has(SequenceIssueKind.TooLate) ? SequenceOutcome.Timeout
                : Has(SequenceIssueKind.OutOfOrder) ? SequenceOutcome.OutOfOrder
                : Has(SequenceIssueKind.Duplicate) ? SequenceOutcome.Duplicate
                : SequenceOutcome.Complete;
        }

        /// <summary>Near the edges of the searched period a missing event may simply lie outside it.</summary>
        private bool AddBoundaryIssue(List<SequenceIssue> issues, List<(string Name, int Index)> missing, TimeSpan within, ObservedPeriod period)
        {
            var firstObserved = plan.Events.First(e => e.Role != EventRole.Forbidden && _events[e.Index].Count > 0).Index;
            if (missing.Exists(m => m.Index > firstObserved) && start + within > period.End)
            {
                issues.Add(new(SequenceIssueKind.PeriodBoundary, null, "The searched records end before the time limit, so the rest may still follow."));
                return true;
            }

            if (missing.TrueForAll(m => m.Index < firstObserved) && start - within < period.Start)
            {
                issues.Add(new(SequenceIssueKind.PeriodBoundary, null, "The sequence may have started before the searched records begin."));
                return true;
            }

            return false;
        }

        private void AddOrderIssues(List<SequenceIssue> issues)
        {
            foreach (var e in plan.Events)
            {
                if (e.Role == EventRole.Forbidden || _events[e.Index].Count == 0)
                {
                    continue;
                }

                var first = _events[e.Index][0].Timestamp;
                DateTimeOffset? previous = null;
                foreach (var before in EventsIn(plan.Predecessors[e.Index]))
                {
                    if (before.Role == EventRole.Forbidden || _events[before.Index].Count == 0)
                    {
                        continue;
                    }

                    // Only the occurrences the step needs count; duplicates may come later.
                    var needed = _events[before.Index][Math.Min(before.MinCount, _events[before.Index].Count) - 1].Timestamp;
                    if (needed - first > plan.Tolerance)
                    {
                        issues.Add(new(SequenceIssueKind.OutOfOrder, e.Name, $"'{e.Name}' was logged {Format(needed - first)} before '{before.Name}'."));
                    }

                    previous = previous is null || needed > previous ? needed : previous;
                }

                if (e.Within is { } within && previous is { } p && first - p > within)
                {
                    issues.Add(new(SequenceIssueKind.TooLate, e.Name, $"'{e.Name}' came {Format(first - p)} after the step before it; the limit is {Format(within)}."));
                }
            }
        }

        private void CollectMissing(IReadOnlyList<SequenceNode> nodes, List<(string Name, int Index)> missing)
        {
            foreach (var node in nodes)
            {
                switch (node)
                {
                    case EventNode { Role: EventRole.Required } e when _events[e.Index].Count < e.MinCount:
                        missing.Add((e.MinCount == 1 ? e.Name : $"{e.Name} ({_events[e.Index].Count} of {e.MinCount})", e.Index));
                        break;
                    case BranchNode { RequiresAll: true } b:
                        foreach (var branch in b.Branches)
                        {
                            CollectMissing(branch, missing);
                        }

                        break;
                    case BranchNode b when !IsNodeSatisfied(b):
                        if (b.Branches.FirstOrDefault(IsStarted) is { } started)
                        {
                            CollectMissing(started, missing);
                        }
                        else
                        {
                            var options = b.Branches.Select(x => EventsIn(x).First(e => e.Role == EventRole.Required)).ToList();
                            missing.Add((string.Join(" or ", options.Select(o => o.Name)), options[0].Index));
                        }

                        break;
                }
            }
        }

        private string? BrokenTransition(List<(string Name, int Index)> missing)
        {
            foreach (var (name, index) in missing)
            {
                if (EventsIn(plan.Predecessors[index]).LastOrDefault(e => _events[e.Index].Count > 0) is { } last)
                {
                    return $"{last.Name} → {name}";
                }
            }

            return null;
        }

        private static string Format(TimeSpan value) => DurationText.Humanize(value);
    }
}
