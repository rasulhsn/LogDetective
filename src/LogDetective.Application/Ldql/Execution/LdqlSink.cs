using LogDetective.Application.Ldql.Semantics;

namespace LogDetective.Application.Ldql.Execution;

/// <summary>
/// One operator of the pipeline. Rows are pushed through; operators that need all rows keep only what they need and
/// send their result on when the input ends.
/// </summary>
public abstract class LdqlSink
{
    /// <summary>Returns false when no further rows are wanted.</summary>
    public abstract bool Push(LdqlRow row);

    /// <summary>The input has ended.</summary>
    public abstract void Complete();
}

/// <summary>A step of the plan: described for people, and able to create its operator.</summary>
public sealed record PipelineStage(string Name, string Description, bool HoldsRows, Func<LdqlSink, RunState, LdqlSink> Create);

internal sealed class FilterSink(IReadOnlyList<Func<LdqlRow, bool>> conditions, LdqlSink next) : LdqlSink
{
    public override bool Push(LdqlRow row)
    {
        foreach (var condition in conditions)
        {
            if (!condition(row))
            {
                return true;
            }
        }

        return next.Push(row);
    }

    public override void Complete() => next.Complete();
}

internal sealed class ComputeSink(IReadOnlyList<(int Slot, Func<LdqlRow, object?> Evaluate)> items, LdqlSink next) : LdqlSink
{
    public override bool Push(LdqlRow row)
    {
        foreach (var (slot, evaluate) in items)
        {
            row.Values[slot] = evaluate(row);
        }

        return next.Push(row);
    }

    public override void Complete() => next.Complete();
}

internal sealed class ProjectSink(IReadOnlyList<Func<LdqlRow, object?>> items, LdqlSink next) : LdqlSink
{
    public override bool Push(LdqlRow row) => next.Push(new LdqlRow(items.Select(i => i(row)).ToArray(), row.Entry, row.Detail));

    public override void Complete() => next.Complete();
}

internal sealed class LimitSink(int count, LdqlSink next) : LdqlSink
{
    private int _passed;

    public override bool Push(LdqlRow row) => _passed < count && next.Push(row) && ++_passed < count;

    public override void Complete() => next.Complete();
}

/// <summary>Sorts all rows, or keeps only the best <paramref name="top"/> rows when a LIMIT follows.</summary>
internal sealed class SortSink(IReadOnlyList<(Func<LdqlRow, object?> Evaluate, bool Descending)> keys, int? top, LdqlSink next, RunState state) : LdqlSink
{
    private readonly List<(object?[] Keys, long Order, LdqlRow Row)> _rows = [];
    private long _order;

    public override bool Push(LdqlRow row)
    {
        var values = new object?[keys.Count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = keys[i].Evaluate(row);
        }

        _rows.Add((values, _order++, row));
        if (top is { } count && _rows.Count >= Math.Max(1024, count * 2L))
        {
            Sort();
            _rows.RemoveRange(count, _rows.Count - count);
        }
        else if (_rows.Count >= state.Limits.MaxBuffered)
        {
            state.MarkIncomplete($"Only the first {state.Limits.MaxBuffered:N0} rows were sorted because of the memory limit. Add a LIMIT or a narrower condition.");
            return false;
        }

        return true;
    }

    public override void Complete()
    {
        Sort();
        foreach (var (_, _, row) in top is { } count ? _rows.Take(count) : _rows)
        {
            state.ThrowIfCancelled();
            if (!next.Push(row))
            {
                break;
            }
        }

        next.Complete();
    }

    private void Sort()
    {
        state.ThrowIfCancelled();
        _rows.Sort((a, b) =>
        {
            for (var i = 0; i < keys.Count; i++)
            {
                if (Values.CompareForSort(a.Keys[i], b.Keys[i], keys[i].Descending) is var result and not 0)
                {
                    return result;
                }
            }

            return a.Order.CompareTo(b.Order);
        });
    }
}

/// <summary>Values that identify a group.</summary>
internal readonly struct GroupKey(object?[] values) : IEquatable<GroupKey>
{
    public object?[] Values { get; } = values;

    public bool Equals(GroupKey other) => Values.AsSpan().SequenceEqual(other.Values);

    public override bool Equals(object? obj) => obj is GroupKey other && Equals(other);

    public override int GetHashCode()
    {
        var hash = default(HashCode);
        foreach (var value in Values)
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }
}

internal sealed class GroupSink(
    IReadOnlyList<Func<LdqlRow, object?>> keys,
    IReadOnlyList<(Func<LdqlRow, object?>? Argument, Func<IAccumulator> Create)> aggregates,
    LdqlSink next,
    RunState state) : LdqlSink
{
    private readonly Dictionary<GroupKey, (object?[] Display, IAccumulator[] Accumulators)> _groups = [];

    public override bool Push(LdqlRow row)
    {
        var display = keys.Select(k => k(row)).ToArray();
        var key = new GroupKey(display.Select(Values.GroupKey).ToArray());
        if (!_groups.TryGetValue(key, out var group))
        {
            if (_groups.Count >= state.Limits.MaxGroups)
            {
                state.MarkIncomplete($"There are more than {state.Limits.MaxGroups:N0} groups; the others were left out.");
                return true;
            }

            _groups[key] = group = (display, aggregates.Select(a => a.Create()).ToArray());
        }

        for (var i = 0; i < aggregates.Count; i++)
        {
            group.Accumulators[i].Add(aggregates[i].Argument is { } argument ? argument(row) : true);
        }

        return true;
    }

    public override void Complete()
    {
        foreach (var (display, accumulators) in _groups.Values)
        {
            state.ThrowIfCancelled();
            if (!next.Push(new LdqlRow([.. display, .. accumulators.Select(a => a.Result)])))
            {
                break;
            }
        }

        next.Complete();
    }
}
