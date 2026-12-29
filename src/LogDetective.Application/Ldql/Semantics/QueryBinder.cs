using LogDetective.Application.Common;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Application.Sequences;
using LogDetective.Domain.Fields;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Ldql.Semantics;

/// <summary>A checked query: its pipeline and the columns of its result.</summary>
/// <param name="From">Start of the time range, for sources that can filter by time.</param>
public sealed record BoundQuery(
    IReadOnlyList<PipelineStage> Stages, IReadOnlyList<LdqlColumn> Columns, int SlotCount, DateTimeOffset? From, DateTimeOffset? To, RecordScope Scope);

/// <summary>Semantic analysis: resolves names, checks types and builds the pipeline clause by clause.</summary>
public sealed class QueryBinder
{
    private static readonly string[] DefaultColumns = ["timestamp", "level", "service", "message"];

    private readonly RunState _state;
    private readonly DiagnosticBag _diagnostics;
    private readonly Func<LogEntry, string> _sourceName;
    private readonly RecordScope _records;
    private readonly List<PipelineStage> _stages = [];
    private TableScope? _table;
    private DateTimeOffset? _from;
    private DateTimeOffset? _to;

    private QueryBinder(IReadOnlyDictionary<string, string> sourceNames, IReadOnlyList<VirtualField> virtualFields, RunState state, DiagnosticBag diagnostics, RecordClock? clock)
    {
        _state = state;
        _diagnostics = diagnostics;
        _sourceName = e => sourceNames.GetValueOrDefault(e.SourceId, e.SourceId);
        _records = new RecordScope(new FieldResolver(sourceNames, clock), virtualFields, state);
    }

    private IFieldScope Scope => _table ?? (IFieldScope)_records;

    private ExpressionBinder Expressions => new(Scope, _state, _diagnostics);

    /// <param name="sourceNames">Source ids and the names shown to the user.</param>
    /// <returns>The query, or null when the diagnostics contain errors.</returns>
    public static BoundQuery? Bind(
        LdqlQuery query, IReadOnlyDictionary<string, string> sourceNames, IReadOnlyList<VirtualField> virtualFields, RunState state, DiagnosticBag diagnostics, RecordClock? clock)
    {
        var binder = new QueryBinder(sourceNames, virtualFields, state, diagnostics, clock);
        for (var i = 0; i < query.Clauses.Count; i++)
        {
            binder.Bind(query.Clauses[i], i + 1 < query.Clauses.Count ? query.Clauses[i + 1] : null);
        }

        var columns = binder.FinishColumns();
        return diagnostics.HasErrors
            ? null
            : new BoundQuery(binder._stages, columns, binder._records.SlotCount, binder._from, binder._to, binder._records);
    }

    private void Bind(LdqlClause clause, LdqlClause? following)
    {
        switch (clause)
        {
            case LastClause c when RequireRecords(c, "LAST"):
                AddTimeRange(_state.Now - Min(c.Duration, TimeSpan.FromDays(36500)), null, $"the last {DurationText.Humanize(c.Duration)}");
                break;
            case SinceClause c when RequireRecords(c, "SINCE"):
                BindSince(c);
                break;
            case ExtractClause c when RequireRecords(c, "EXTRACT"):
                BindExtract(c);
                break;
            case LetClause c:
                BindLet(c);
                break;
            case WhereClause c:
                if (Expressions.BindCondition(c.Condition) is { } conditions)
                {
                    Add("Filter", Printer.Print(c.Condition), false, (next, _) => new FilterSink(conditions, next));
                }

                break;
            case CorrelateClause c when RequireRecords(c, "CORRELATE BY"):
                BindCorrelate(c);
                break;
            case SequenceClause c when RequireRecords(c, "SEQUENCE BY"):
                BindSequence(c);
                break;
            case GroupClause c:
                BindGroup(c);
                break;
            case SelectClause c:
                BindSelect(c.Items);
                break;
            case OrderClause c:
                BindOrder(c, following as LimitClause);
                break;
            case LimitClause c:
                Add("Limit", $"first {c.Count:N0} rows", false, (next, _) => new LimitSink(c.Count, next));
                break;
        }
    }

    // ---- Record clauses ----------------------------------------------------------------------------------------

    private void BindSince(SinceClause c)
    {
        var from = Values.ParseTime(c.From);
        var to = c.Until is null ? null : Values.ParseTime(c.Until);
        if (from is null || (c.Until is not null && to is null))
        {
            _diagnostics.Error(c.Span, $"\"{(from is null ? c.From : c.Until)}\" is not a time. Use a form such as \"2026-12-01 08:00\" or \"2026-12-01T08:00:00Z\".");
        }
        else if (to < from)
        {
            _diagnostics.Error(c.Span, "The end of the time range is before its start.");
        }
        else
        {
            AddTimeRange(from, to, to is null ? $"since {c.From}" : $"{c.From} to {c.Until}");
        }
    }

    private void AddTimeRange(DateTimeOffset? from, DateTimeOffset? to, string description)
    {
        _from = from > _from || _from is null ? from : _from;
        _to = to < _to || _to is null ? to : _to;
        Add("Time range", description + "; records without a timestamp are left out", false, (next, _) => new FilterSink(
            [r => r.Entry!.Timestamp is { } t && (from is null || t >= from) && (to is null || t <= to)], next));
    }

    private void BindExtract(ExtractClause c)
    {
        var field = Expressions.Bind(c.Field);
        Func<object, object?>? extract = null;
        try
        {
            if (c.Method == ExtractMethod.Regex)
            {
                var regex = _state.Compile(c.Pattern, ignoreCase: false);
                extract = v => regex.Extract(Values.ToText(v)!);
            }
            else
            {
                var evaluate = FunctionRegistry.All["json_extract"].Prepare([null, c.Pattern], _state);
                extract = v => evaluate([v]);
            }
        }
        catch (ArgumentException ex)
        {
            _diagnostics.Error(c.PatternSpan, $"The pattern is not valid: {ex.Message}");
        }

        // Defined even after an error, so later uses of the name do not cause more errors.
        var slot = _records.Define(c.Name, c.Method == ExtractMethod.Regex ? FieldType.Text : FieldType.Any);
        if (field is not null && extract is not null)
        {
            Add("Extract", $"{c.Name} from {c.Field.Name}", false,
                (next, _) => new ComputeSink([(slot, r => field.Evaluate(r) is { } v ? extract(v) : null)], next));
        }
    }

    private void BindLet(LetClause c)
    {
        foreach (var item in c.Items)
        {
            var bound = Expressions.Bind(item.Expression);
            if (_table is null)
            {
                var slot = _records.Define(item.Name!, bound?.Type ?? FieldType.Any);
                if (bound is not null)
                {
                    Add("Calculate", $"{item.Name} = {Printer.Print(item.Expression)}", false, (next, _) => new ComputeSink([(slot, bound.Evaluate)], next));
                }

                continue;
            }

            var columns = _table.Columns;
            if (!IsFree(columns, item.Name!, item.Span))
            {
                continue;
            }

            _table = new TableScope([.. columns, new LdqlColumn(item.Name!, bound?.Type ?? FieldType.Any)]);
            if (bound is not null)
            {
                var items = Enumerable.Range(0, columns.Count).Select(i => (Func<LdqlRow, object?>)(r => r.Values[i])).Append(bound.Evaluate).ToList();
                Add("Calculate", $"{item.Name} = {Printer.Print(item.Expression)}", false, (next, _) => new ProjectSink(items, next));
            }
        }
    }

    private void BindCorrelate(CorrelateClause c)
    {
        var keys = c.Fields.Select(f => Expressions.Bind(f)).ToList();
        var columns = KeyColumns(c.Fields, keys, CorrelateSink.Columns);
        if (columns is not null)
        {
            var evaluators = keys.Select(k => k!.Evaluate).ToList();
            Add("Correlate", $"by {string.Join(", ", c.Fields.Select(f => f.Name))}" + (c.Within is { } w ? $", new group after a gap of {DurationText.Humanize(w)}" : string.Empty),
                true, (next, state) => new CorrelateSink(evaluators, c.Within, _sourceName, next, state));
        }

        _table = new TableScope(columns ?? CorrelateSink.Columns);
    }

    private void BindSequence(SequenceClause c)
    {
        var keys = c.By.Select(f => Expressions.Bind(f)).ToList();
        var conditions = new List<Func<LdqlRow, bool>>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nodes = Convert(c.Steps);

        if (conditions.Count > 0 && !HasRequired(c.Steps))
        {
            _diagnostics.Error(c.Span, "A sequence needs at least one required event.");
        }

        if (c.Steps[0] is EventStep { Presence: StepPresence.Forbidden } first)
        {
            _diagnostics.Error(first.Span, "A sequence cannot begin with NOT: a forbidden event needs an event before it.");
        }

        var columns = KeyColumns(c.By, keys, SequenceSink.Columns);
        if (columns is not null && !_diagnostics.HasErrors)
        {
            var plan = new SequencePlan(nodes) { Within = c.Within, Tolerance = c.Tolerance, Overlapping = c.Overlapping, Strict = c.Strict };
            var evaluators = keys.Select(k => k!.Evaluate).ToList();
            Add("Match sequence", $"{plan.Events.Count} events by {string.Join(", ", c.By.Select(f => f.Name))}" +
                                  (c.Within is { } w ? $" within {DurationText.Humanize(w)}" : ", no time limit") + $", find {Printer.Keyword(c.Find)}",
                true, (next, state) => new SequenceSink(evaluators, conditions, plan, c.Find, next, state));
        }

        _table = new TableScope(columns ?? SequenceSink.Columns);

        IReadOnlyList<SequenceNode> Convert(IReadOnlyList<SequenceStep> steps) => steps.Select(ConvertStep).ToList();

        SequenceNode ConvertStep(SequenceStep step)
        {
            switch (step)
            {
                case EventStep e:
                    var index = conditions.Count;
                    var parts = Expressions.BindCondition(e.Condition) ?? [];
                    conditions.Add(r => parts.All(p => p(r)));
                    var name = e.Name ?? DefaultName(e.Condition);
                    for (var n = 2; !names.Add(name); n++)
                    {
                        name = $"{e.Name ?? DefaultName(e.Condition)} #{n}";
                    }

                    return new EventNode(index, name)
                    {
                        Role = (EventRole)(int)e.Presence, MinCount = e.MinCount, MaxCount = e.MaxCount, Within = e.Within,
                    };
                case AllOfStep a:
                    return new BranchNode(true, a.Branches.Select(Convert).ToList());
                case AnyOfStep a:
                    foreach (var branch in a.Branches.Where(b => !HasRequired(b)))
                    {
                        _diagnostics.Error(branch[0].Span, "Each branch of ANY OF needs at least one required event.");
                    }

                    return new BranchNode(false, a.Branches.Select(Convert).ToList());
                default:
                    throw new NotSupportedException(step.GetType().Name);
            }
        }

        static bool HasRequired(IReadOnlyList<SequenceStep> steps) => steps.Any(s => s switch
        {
            EventStep e => e.Presence == StepPresence.Required,
            AllOfStep a => a.Branches.Any(HasRequired),
            AnyOfStep a => a.Branches.All(HasRequired),
            _ => false,
        });

        static string DefaultName(LdqlExpression condition) =>
            condition is BinaryExpression { Operator: "CONTAINS", Right: LiteralExpression { Value: string text } } ? text : Printer.Print(condition);
    }

    // ---- Row clauses -------------------------------------------------------------------------------------------

    private void BindGroup(GroupClause c)
    {
        var keys = c.Keys.Select(k => (Name: NameOf(k), k.Span, Bound: Expressions.Bind(k.Expression))).ToList();
        var aggregates = new List<(string Name, TextSpan Span, FieldType Type, Func<LdqlRow, object?>? Argument, Func<IAccumulator> Create)>();
        if (!c.Aggregates.Any(a => NameOf(a).Equals("count", StringComparison.OrdinalIgnoreCase)))
        {
            aggregates.Add(("count", c.Span, FieldType.Number, null, AggregateRegistry.All["count"].Create([], _state)));
        }

        foreach (var item in c.Aggregates)
        {
            if (item.Expression is not CallExpression call || !AggregateRegistry.All.TryGetValue(call.Function, out var definition))
            {
                _diagnostics.Error(item.Span, $"An aggregate was expected here: {string.Join(", ", AggregateRegistry.All.Values.Select(a => a.Signature))}.");
                continue;
            }

            if (Expressions.BindArguments(call, definition.Name, definition.Parameters, isVariadic: false) is not { } arguments)
            {
                continue;
            }

            try
            {
                aggregates.Add((NameOf(item), item.Span, definition.ReturnType(arguments.Count > 0 ? arguments[0].Type : FieldType.Any),
                    arguments.Count > 0 ? arguments[0].Evaluate : null, definition.Create(arguments.Skip(1).Select(a => a.Constant).ToList(), _state)));
            }
            catch (ArgumentException ex)
            {
                _diagnostics.Error(item.Span, $"{definition.Name}: {ex.Message}");
            }
        }

        var columns = Columns([.. keys.Select(k => (k.Name, k.Span, k.Bound?.Type ?? FieldType.Any)), .. aggregates.Select(a => (a.Name, a.Span, a.Type))]);
        if (keys.TrueForAll(k => k.Bound is not null))
        {
            var evaluators = keys.Select(k => k.Bound!.Evaluate).ToList();
            var accumulators = aggregates.Select(a => (a.Argument, a.Create)).ToList();
            Add("Group", $"by {string.Join(", ", keys.Select(k => k.Name))}; calculate {string.Join(", ", aggregates.Select(a => a.Name))}",
                true, (next, state) => new GroupSink(evaluators, accumulators, next, state));
        }

        _table = new TableScope(columns);
    }

    private void BindSelect(IReadOnlyList<NamedExpression> items)
    {
        var bound = items.Select(i => (Name: NameOf(i), i.Span, Bound: Expressions.Bind(i.Expression))).ToList();
        var columns = Columns(bound.Select(b => (b.Name, b.Span, b.Bound?.Type ?? FieldType.Any)));
        if (bound.TrueForAll(b => b.Bound is not null))
        {
            var evaluators = bound.Select(b => b.Bound!.Evaluate).ToList();
            Add("Select", string.Join(", ", columns.Select(c => c.Name)), false, (next, _) => new ProjectSink(evaluators, next));
        }

        _table = new TableScope(columns);
    }

    private void BindOrder(OrderClause c, LimitClause? limit)
    {
        var keys = c.Items.Select(i => (Bound: Expressions.Bind(i.Expression), i.Descending)).ToList();
        if (keys.TrueForAll(k => k.Bound is not null))
        {
            var evaluators = keys.Select(k => (k.Bound!.Evaluate, k.Descending)).ToList();
            Add("Sort", string.Join(", ", c.Items.Select(i => Printer.Print(i.Expression) + (i.Descending ? " DESC" : string.Empty))) +
                        (limit is null ? string.Empty : $"; keeps only the first {limit.Count:N0} rows in memory"),
                true, (next, state) => new SortSink(evaluators, limit?.Count, next, state));
        }
    }

    /// <summary>A result of records shows the usual columns and everything the query calculated.</summary>
    private IReadOnlyList<LdqlColumn> FinishColumns()
    {
        if (_table is null)
        {
            BindSelect([
                .. DefaultColumns.Concat(_records.Defined.Select(d => d.Name).Where(n => !DefaultColumns.Contains(n, FieldNameComparer.Instance)))
                    .Select(n => new NamedExpression(new FieldExpression(new FieldPath([new(n, 0)])), n)),
            ]);
        }

        return _table!.Columns;
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private void Add(string name, string description, bool holdsRows, Func<LdqlSink, RunState, LdqlSink> create) =>
        _stages.Add(new PipelineStage(name, description, holdsRows, create));

    private bool RequireRecords(LdqlClause clause, string name)
    {
        if (_table is null)
        {
            return true;
        }

        _diagnostics.Error(clause.Span, $"{name} works on log records. Put it before SELECT, GROUP BY, CORRELATE BY and SEQUENCE BY.");
        return false;
    }

    private IReadOnlyList<LdqlColumn>? KeyColumns(IReadOnlyList<FieldExpression> fields, IReadOnlyList<BoundExpression?> keys, IReadOnlyList<LdqlColumn> rest)
    {
        var columns = Columns([.. fields.Select((f, i) => (f.Name, f.Span, keys[i]?.Type ?? FieldType.Any)), .. rest.Select(r => (r.Name, default(TextSpan), r.Type))]);
        return keys.Contains(null) ? null : columns;
    }

    private List<LdqlColumn> Columns(IEnumerable<(string Name, TextSpan Span, FieldType Type)> items)
    {
        var columns = new List<LdqlColumn>();
        foreach (var (name, span, type) in items)
        {
            if (IsFree(columns, name, span))
            {
                columns.Add(new LdqlColumn(name, type));
            }
        }

        return columns;
    }

    private bool IsFree(IReadOnlyList<LdqlColumn> columns, string name, TextSpan span)
    {
        if (!columns.Any(c => FieldNames.AreEqual(c.Name, name)))
        {
            return true;
        }

        _diagnostics.Error(span, $"The name '{name}' is used twice. Give one of them another name with AS.");
        return false;
    }

    private static string NameOf(NamedExpression item) => item.Name ?? item.Expression switch
    {
        FieldExpression f => f.Name,
        CallExpression { Function: var f, Arguments.Count: 0 } => f.ToLowerInvariant(),
        var e => Printer.Print(e),
    };

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
