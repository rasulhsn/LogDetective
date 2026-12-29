using System.Diagnostics;
using System.Runtime.CompilerServices;
using LogDetective.Application.Definitions;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Planning;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Application.Masking;
using LogDetective.Application.Queries;
using LogDetective.Application.Sequences;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Sources;

namespace LogDetective.Application.Ldql.Execution;

/// <summary>
/// Checks, explains and runs LDQL queries. Reading goes through <see cref="QueryOrchestrator"/>, so sources keep their
/// isolation, limits and backpressure. LDQL has no statement that writes, and no way to call code.
/// </summary>
public sealed class LdqlEngine(QueryOrchestrator orchestrator, IWorkspaceDefinitions definitions, SensitiveDataMasker masker, TimeProvider time)
{
    private const int BatchSize = 500;
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Finds errors and builds the plan without reading any log data.</summary>
    public LdqlAnalysis Analyze(string text, IReadOnlyList<LogSource> sources, LdqlLimits? limits = null)
    {
        var prepared = Prepare(text, sources, limits ?? new LdqlLimits(), CancellationToken.None);
        return new LdqlAnalysis(prepared.Query, prepared.Diagnostics, prepared.Plan);
    }

    /// <exception cref="LdqlException">The query has errors.</exception>
    public async IAsyncEnumerable<LdqlEvent> ExecuteAsync(
        string text, IReadOnlyList<LogSource> sources, LdqlLimits limits, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var prepared = Prepare(text, sources, limits, cancellationToken);
        if (prepared is not { Plan: { } plan, Bound: { } bound })
        {
            throw new LdqlException(prepared.Diagnostics);
        }

        yield return new LdqlStarted(plan);

        var stopwatch = Stopwatch.StartNew();
        var state = prepared.State;
        var output = new OutputSink(limits.MaxRows, state);
        LdqlSink pipeline = output;
        foreach (var stage in bound.Stages.Reverse())
        {
            pipeline = stage.Create(pipeline, state);
        }

        var problems = new List<string>();
        var notes = plan.Sources.SelectMany(s => s.Plan.Notes.Select(n => $"{s.Source.Name}: {n}")).Distinct().ToList();
        long read = 0;
        var wantsMore = true;
        var lastProgress = TimeSpan.Zero;
        var selected = plan.Sources.Select(s => s.Source).ToList();
        await foreach (var item in orchestrator.ExecuteAsync(selected, prepared.SourceQuery!, applyMasking: false, cancellationToken))
        {
            switch (item)
            {
                case EntriesReceived batch:
                    read += batch.Entries.Count;
                    foreach (var entry in batch.Entries)
                    {
                        if (!pipeline.Push(new LdqlRow(bound.SlotCount == 0 ? [] : new object?[bound.SlotCount], entry)))
                        {
                            wantsMore = false;
                            break;
                        }
                    }

                    break;
                case SourceFailed failed:
                    problems.Add($"{failed.SourceName}: {failed.Message} {failed.RecordsReceived:N0} record(s) were received before that.");
                    break;
                case SourceCompleted { PartialReasons.Count: > 0 } partial:
                    problems.Add($"{selected.First(s => s.Id == partial.SourceId).Name} was read in part. {string.Join(" ", partial.PartialReasons.Take(5))}");
                    break;
                case QueryCompleted { LimitReached: true }:
                    problems.Add($"Reading stopped after {limits.MaxRecords:N0} records. Choose a shorter time range or a narrower condition.");
                    break;
            }

            if (output.Take(BatchSize) is { } rows)
            {
                yield return Deliver(rows, plan.Columns);
            }

            if (!wantsMore)
            {
                break; // leaving the loop stops the sources
            }

            if (stopwatch.Elapsed - lastProgress >= ProgressInterval)
            {
                lastProgress = stopwatch.Elapsed;
                yield return new LdqlProgress(read, stopwatch.Elapsed);
            }
        }

        // The orchestrator reports cancellation as an event; here it ends the query.
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Run(pipeline.Complete, cancellationToken);
        while (output.Take(1) is { } rest)
        {
            yield return Deliver(rest, plan.Columns);
        }

        yield return new LdqlCompleted(new LdqlReport
        {
            Rows = output.Total,
            RecordsRead = read,
            Duration = stopwatch.Elapsed,
            IncompleteReasons = [.. problems, .. state.IncompleteReasons],
            Notes = [.. notes, .. state.Notes],
        });
    }

    /// <summary>
    /// Runs a query over records that are already in memory, such as the current results or a live view. FROM is ignored:
    /// the records are the input.
    /// </summary>
    /// <exception cref="LdqlException">The query has errors.</exception>
    public LdqlResult Evaluate(string text, IEnumerable<LogEntry> entries, IReadOnlyList<LogSource> sources, LdqlLimits limits, CancellationToken cancellationToken)
    {
        var parsed = Parser.Parse(text);
        var diagnostics = new DiagnosticBag(text);
        var state = new RunState(limits, time.GetUtcNow(), cancellationToken);
        var bound = Bind(parsed.Query, sources.ToDictionary(s => s.Id, s => s.Name), state, diagnostics);
        if (bound is null || parsed.HasErrors)
        {
            throw new LdqlException([.. parsed.Diagnostics, .. diagnostics.Items]);
        }

        var stopwatch = Stopwatch.StartNew();
        var output = new OutputSink(limits.MaxRows, state);
        LdqlSink pipeline = output;
        foreach (var stage in bound.Stages.Reverse())
        {
            pipeline = stage.Create(pipeline, state);
        }

        long read = 0;
        foreach (var entry in entries)
        {
            if (read++ % BatchSize == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (!pipeline.Push(new LdqlRow(bound.SlotCount == 0 ? [] : new object?[bound.SlotCount], entry)))
            {
                break;
            }
        }

        pipeline.Complete();
        return new LdqlResult(bound.Columns, Deliver(output.Take(0)!, bound.Columns).Rows, new LdqlReport
        {
            Rows = output.Total, RecordsRead = read, Duration = stopwatch.Elapsed, IncompleteReasons = [.. state.IncompleteReasons], Notes = [.. state.Notes],
        });
    }

    private BoundQuery? Bind(LdqlQuery query, IReadOnlyDictionary<string, string> sourceNames, RunState state, DiagnosticBag diagnostics) =>
        QueryBinder.Bind(query, sourceNames, definitions.VirtualFields, state, diagnostics, RecordClock.Create(definitions.Relationships, sourceNames));

    private Prepared Prepare(string text, IReadOnlyList<LogSource> sources, LdqlLimits limits, CancellationToken cancellationToken)
    {
        var parsed = Parser.Parse(text);
        var diagnostics = new DiagnosticBag(text);
        var state = new RunState(limits, time.GetUtcNow(), cancellationToken);
        var selected = SelectSources(parsed.Query, sources, diagnostics);
        var names = sources.ToDictionary(s => s.Id, s => s.Name);
        var bound = Bind(parsed.Query, names, state, diagnostics);
        IReadOnlyList<LdqlDiagnostic> all = [.. parsed.Diagnostics, .. diagnostics.Items];
        if (bound is null || parsed.HasErrors)
        {
            return new Prepared(parsed.Query, all, null, null, null, state);
        }

        var sourceQuery = SourcePushdown.Build(parsed.Query, bound, limits);
        var plans = orchestrator.Plan(selected, sourceQuery).Zip(selected, (p, s) => new LdqlSourcePlan(s, p.Plan)).ToList();
        return new Prepared(parsed.Query, all, bound, sourceQuery, new LdqlPlan(plans, bound.Stages, bound.Columns), state);
    }

    private static IReadOnlyList<LogSource> SelectSources(LdqlQuery query, IReadOnlyList<LogSource> sources, DiagnosticBag diagnostics)
    {
        if (query.IsAllSources)
        {
            if (sources.Count == 0)
            {
                diagnostics.Error(query.Span with { Length = 0 }, "The workspace has no enabled source. Add one first.");
            }

            return sources;
        }

        var selected = new List<LogSource>();
        foreach (var name in query.Sources)
        {
            var matches = sources.Where(s => s.Name.Equals(name.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
            {
                diagnostics.Error(name.Span, $"There is no enabled source named '{name.Name}'.{Suggestion.For(name.Name, sources.Select(s => s.Name))}");
            }

            selected.AddRange(matches.Except(selected));
        }

        return selected;
    }

    private LdqlRows Deliver(IReadOnlyList<LdqlRow> rows, IReadOnlyList<LdqlColumn> columns) => new(!masker.IsEnabled
        ? rows
        : rows.Select(r => new LdqlRow(
            r.Values.Select((v, i) => masker.ApplyToValue(v, columns[i].Name)).ToArray(),
            r.Entry is null ? null : masker.Apply(r.Entry),
            r.Detail is SequenceMatch match
                ? match.WithEntries(masker.Apply) with { Key = match.Key.Select((k, i) => masker.ApplyToValue(k, columns[i].Name)).ToList() }
                : r.Detail)).ToList());

    private sealed record Prepared(
        LdqlQuery Query, IReadOnlyList<LdqlDiagnostic> Diagnostics, BoundQuery? Bound, Domain.Queries.LogQuery? SourceQuery, LdqlPlan? Plan, RunState State);

    /// <summary>End of the pipeline: collects rows until they are delivered.</summary>
    private sealed class OutputSink(int maxRows, RunState state) : LdqlSink
    {
        private List<LdqlRow> _rows = [];

        public int Total { get; private set; }

        public override bool Push(LdqlRow row)
        {
            if (Total == maxRows)
            {
                state.MarkIncomplete($"Only the first {maxRows:N0} rows are shown.");
                return false;
            }

            Total++;
            _rows.Add(row);
            return true;
        }

        public override void Complete()
        {
        }

        /// <summary>All waiting rows, or null when there are fewer than <paramref name="minimum"/>.</summary>
        public IReadOnlyList<LdqlRow>? Take(int minimum)
        {
            if (_rows.Count < minimum)
            {
                return null;
            }

            var rows = _rows;
            _rows = [];
            return rows;
        }
    }
}
