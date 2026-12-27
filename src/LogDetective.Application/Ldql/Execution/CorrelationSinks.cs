using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Application.Sequences;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Ldql.Execution;

/// <summary>CORRELATE BY: summarizes the records that share an identifier.</summary>
internal sealed class CorrelateSink(
    IReadOnlyList<Func<LdqlRow, object?>> keys, TimeSpan? within, Func<LogEntry, string> sourceName, LdqlSink next, RunState state) : LdqlSink
{
    public static readonly IReadOnlyList<LdqlColumn> Columns =
    [
        new("count", FieldType.Number), new("duration", FieldType.Duration), new("start_time", FieldType.Time), new("end_time", FieldType.Time),
        new("services", FieldType.Text), new("service_count", FieldType.Number), new("sources", FieldType.Text), new("source_count", FieldType.Number),
        new("error_count", FieldType.Number),
    ];

    private readonly Dictionary<GroupKey, Group> _groups = [];
    private long _withoutKey;
    private long _withoutTime;
    private long _buffered;

    public override bool Push(LdqlRow row)
    {
        var values = keys.Select(k => k(row)).ToArray();
        if (values.Contains(null))
        {
            _withoutKey++;
            return true;
        }

        var key = new GroupKey(values.Select(Values.GroupKey).ToArray());
        if (!_groups.TryGetValue(key, out var group))
        {
            if (_groups.Count >= state.Limits.MaxGroups)
            {
                state.MarkIncomplete($"There are more than {state.Limits.MaxGroups:N0} identifiers; the others were left out.");
                return true;
            }

            _groups[key] = group = new Group(values);
        }

        var entry = row.Entry!;
        var item = new Item(entry.Timestamp, entry.ServiceName, sourceName(entry), entry.Severity >= LogSeverity.Error && entry.Severity != LogSeverity.Unknown);
        if (within is null)
        {
            group.Summary.Add(item);
            return true;
        }

        if (item.Timestamp is null)
        {
            _withoutTime++;
            return true;
        }

        if (++_buffered > state.Limits.MaxBuffered)
        {
            state.MarkIncomplete($"Only the first {state.Limits.MaxBuffered:N0} records were correlated because of the memory limit.");
            return false;
        }

        group.Items.Add(item);
        return true;
    }

    public override void Complete()
    {
        if (_withoutKey > 0)
        {
            state.AddNote($"{_withoutKey:N0} record(s) have no value for the correlation field and were left out.");
        }

        if (_withoutTime > 0)
        {
            state.AddNote($"{_withoutTime:N0} record(s) without a timestamp were left out because WITHIN needs one.");
        }

        foreach (var group in _groups.Values)
        {
            state.ThrowIfCancelled();
            if (!Split(group).All(s => next.Push(new LdqlRow([.. group.Key, .. s.ToColumns()]))))
            {
                break;
            }
        }

        next.Complete();
    }

    private IEnumerable<Summary> Split(Group group)
    {
        if (within is not { } gap)
        {
            yield return group.Summary;
            yield break;
        }

        Summary? current = null;
        DateTimeOffset previous = default;
        foreach (var item in group.Items.OrderBy(i => i.Timestamp))
        {
            if (current is not null && item.Timestamp!.Value - previous > gap)
            {
                yield return current;
                current = null;
            }

            (current ??= new Summary()).Add(item);
            previous = item.Timestamp!.Value;
        }

        if (current is not null)
        {
            yield return current;
        }
    }

    private readonly record struct Item(DateTimeOffset? Timestamp, string? Service, string Source, bool IsError);

    private sealed class Group(object?[] key)
    {
        public object?[] Key => key;

        public Summary Summary { get; } = new();

        public List<Item> Items { get; } = [];
    }

    private sealed class Summary
    {
        private readonly SortedSet<string> _services = new(StringComparer.OrdinalIgnoreCase);
        private readonly SortedSet<string> _sources = new(StringComparer.OrdinalIgnoreCase);
        private long _count;
        private long _errors;
        private DateTimeOffset? _start;
        private DateTimeOffset? _end;

        public void Add(Item item)
        {
            _count++;
            _errors += item.IsError ? 1 : 0;
            _sources.Add(item.Source);
            if (item.Service is not null)
            {
                _services.Add(item.Service);
            }

            if (item.Timestamp is { } time)
            {
                _start = _start is null || time < _start ? time : _start;
                _end = _end is null || time > _end ? time : _end;
            }
        }

        public object?[] ToColumns() =>
        [
            _count, _end - _start, _start, _end, string.Join(", ", _services), (long)_services.Count,
            string.Join(", ", _sources), (long)_sources.Count, _errors,
        ];
    }
}

/// <summary>SEQUENCE BY: collects matching events per identifier and evaluates the pattern when the input ends.</summary>
internal sealed class SequenceSink(
    IReadOnlyList<Func<LdqlRow, object?>> keys,
    IReadOnlyList<Func<LdqlRow, bool>> steps,
    SequencePlan plan,
    SequenceFind find,
    LdqlSink next,
    RunState state) : LdqlSink
{
    public static readonly IReadOnlyList<LdqlColumn> Columns =
    [
        new("outcome", FieldType.Text), new("steps_seen", FieldType.Number), new("steps_expected", FieldType.Number), new("missing", FieldType.Text),
        new("issues", FieldType.Text), new("duration", FieldType.Duration), new("start_time", FieldType.Time), new("end_time", FieldType.Time),
    ];

    private readonly Dictionary<GroupKey, (object?[] Key, List<SequenceInput> Events)> _groups = [];
    private DateTimeOffset _first = DateTimeOffset.MaxValue;
    private DateTimeOffset _last = DateTimeOffset.MinValue;
    private long _withoutKey;
    private long _withoutTime;
    private long _buffered;

    public override bool Push(LdqlRow row)
    {
        var entry = row.Entry!;
        if (entry.Timestamp is { } time)
        {
            _first = time < _first ? time : _first;
            _last = time > _last ? time : _last;
        }

        ulong mask = 0;
        for (var i = 0; i < steps.Count; i++)
        {
            mask |= steps[i](row) ? 1UL << i : 0;
        }

        if (mask == 0 && !plan.Strict)
        {
            return true;
        }

        var values = keys.Select(k => k(row)).ToArray();
        if (values.Contains(null))
        {
            _withoutKey += mask == 0 ? 0 : 1;
            return true;
        }

        if (entry.Timestamp is null)
        {
            _withoutTime++;
            return true;
        }

        var key = new GroupKey(values.Select(Values.GroupKey).ToArray());
        if (!_groups.TryGetValue(key, out var group))
        {
            if (_groups.Count >= state.Limits.MaxGroups)
            {
                state.MarkIncomplete($"There are more than {state.Limits.MaxGroups:N0} identifiers; the others were left out.");
                return true;
            }

            _groups[key] = group = (values, []);
        }

        group.Events.Add(new SequenceInput(entry.Timestamp.Value, mask, entry));
        if (++_buffered < state.Limits.MaxBuffered)
        {
            return true;
        }

        state.MarkIncomplete($"Only the first {state.Limits.MaxBuffered:N0} events were evaluated because of the memory limit. Events reported as missing may be among the others.");
        return false;
    }

    public override void Complete()
    {
        if (_withoutKey > 0)
        {
            state.AddNote($"{_withoutKey:N0} matching event(s) have no value for the correlation field and were left out.");
        }

        if (_withoutTime > 0)
        {
            state.AddNote($"{_withoutTime:N0} event(s) without a timestamp were left out because their order is unknown.");
        }

        var counts = new SortedDictionary<SequenceOutcome, int>();
        var wanted = true;
        foreach (var (key, events) in _groups.Values)
        {
            state.ThrowIfCancelled();
            foreach (var match in SequenceEvaluator.Evaluate(plan, key, events, new ObservedPeriod(_first, _last)))
            {
                counts[match.Outcome] = counts.GetValueOrDefault(match.Outcome) + 1;
                wanted = wanted && (!IsWanted(match) || next.Push(ToRow(match)));
            }
        }

        if (counts.Count > 0)
        {
            state.AddNote($"{counts.Values.Sum():N0} sequence(s) evaluated: {string.Join(", ", counts.Select(c => $"{c.Value:N0} {Printer.Keyword(Enum.Parse<SequenceFind>(c.Key.ToString())).Replace('_', ' ').ToLowerInvariant()}"))}.");
        }

        next.Complete();
    }

    private bool IsWanted(SequenceMatch match) => find switch
    {
        SequenceFind.Any => true,
        SequenceFind.Complete => match.Outcome is SequenceOutcome.Complete or SequenceOutcome.OutOfOrder or SequenceOutcome.Duplicate,
        SequenceFind.Incomplete => match.Outcome == SequenceOutcome.Incomplete || (match.Outcome == SequenceOutcome.Violated && match.Missing.Count > 0),
        SequenceFind.Timeout => match.Has(SequenceIssueKind.TooLate),
        SequenceFind.Open => match.Outcome == SequenceOutcome.Open,
        SequenceFind.OutOfOrder => match.Has(SequenceIssueKind.OutOfOrder),
        SequenceFind.Duplicate => match.Has(SequenceIssueKind.Duplicate),
        _ => match.Outcome == SequenceOutcome.Violated,
    };

    private static LdqlRow ToRow(SequenceMatch match) => new(
        [
            .. match.Key, match.Outcome.ToString(), (long)match.Steps.Count(s => s.Role != EventRole.Forbidden && s.Events.Count > 0),
            (long)match.Steps.Count(s => s.Role == EventRole.Required), string.Join(", ", match.Missing),
            string.Join(" ", match.Issues.Select(i => i.Message)), match.Duration, match.Start, match.End,
        ],
        detail: match);
}
