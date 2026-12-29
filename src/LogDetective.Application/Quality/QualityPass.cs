using System.Collections.Concurrent;
using LogDetective.Application.Common;
using LogDetective.Application.Masking;
using LogDetective.Application.Quality.Collectors;
using LogDetective.Application.Quality.Records;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Quality;

/// <summary>
/// One pass over records that all rules share. <see cref="Examine"/> does the work that needs only one record and can run on
/// several threads; <see cref="Add"/> takes the results in the order of the records, so the outcome never depends on the
/// number of threads.
/// </summary>
internal sealed class QualityPass
{
    private const int MaxSearchedText = 100_000;
    private const int MaxLanes = 4;

    /// <summary>For fewer records, distributing the work takes longer than doing it.</summary>
    private const int SmallBatch = 64;

    private readonly RecordReading _reading;
    private readonly QualityOptions _options;
    private readonly SensitiveDataMasker _masker;
    private readonly OperationAnalyzer _operations;
    private readonly Workspace _workspace;
    private readonly string? _service;
    private readonly string? _version;
    private readonly List<Run> _runs = [];
    private readonly List<IRecordCollector> _collectors = [];
    private readonly IReadOnlyList<Lane> _lanes;
    private readonly Dictionary<Type, IRecordCollector> _shared = [];

    public QualityPass(
        IReadOnlyList<ILogQualityRule> rules, QualityProfile profile, QualityOptions options, SensitiveDataMasker masker, OperationAnalyzer operations, Workspace workspace,
        bool isMasked = false, string? service = null, string? version = null)
    {
        (_service, _version) = (service, version);
        _options = options;
        _masker = masker.AlwaysOn();
        _operations = operations;
        _workspace = workspace;
        _reading = new RecordReading(profile, workspace.Sources.ToDictionary(s => s.Id, s => s.Name));
        Profile = profile;
        // The order matters: later collectors use the pattern that the first one finds.
        Templates = Share(() => new TemplateCollector());
        Volume = Share(() => new VolumeCollector());
        Services = Share(() => new ServiceCollector());
        Fields = Share(() => new FieldCollector());
        Identifiers = Share(() => new IdentifierCollector());
        Sampler = Share(() => new OperationSampler(options.OperationRecords));
        foreach (var rule in rules.OrderBy(r => r.Info.Id, StringComparer.Ordinal))
        {
            var isEnabled = profile.SettingsOf(rule.Info.Id)?.IsEnabled ?? true;
            var used = new HashSet<IRecordCollector>();
            var context = new QualityRuleContext(rule.Info, profile, options, isMasked, (type, create) =>
            {
                var collector = Share(type, create);
                used.Add(collector);
                return collector;
            }, Evidence);
            var run = new Run(rule.Info, context, isEnabled, used);
            if (isEnabled)
            {
                try
                {
                    rule.Start(context);
                    run.Tally = context.Judgement is null && context.OrderedJudgement is null ? null : context.NewTally();
                }
                catch (Exception ex)
                {
                    run.Problem = "The rule could not be started: " + SensitiveDataDetector.Mask(ex.Message);
                }
            }

            _runs.Add(run);
        }

        _lanes = CreateLanes();
    }

    /// <summary>
    /// Collectors and the rules that read them record by record. Lanes share nothing but the records and their patterns, so
    /// they can work on a batch at the same time and still see every record in order.
    /// </summary>
    private sealed record Lane(List<IRecordCollector> Collectors, List<Run> Rules);

    private List<Lane> CreateLanes()
    {
        var lanes = _collectors.Where(c => c != Templates).Select(c => new Lane([c], [])).ToList();
        foreach (var run in _runs.Where(r => r is { IsEnabled: true, Context.OrderedJudgement: not null }))
        {
            var own = lanes.Where(l => l.Collectors.Exists(run.Used.Contains)).ToList();
            var joined = new Lane([.. own.SelectMany(l => l.Collectors)], [.. own.SelectMany(l => l.Rules), run]);
            lanes.RemoveAll(own.Contains);
            lanes.Add(joined);
        }

        // The longest work first, so that no lane is started when the others have finished.
        return lanes.OrderByDescending(l => l.Collectors.Contains(Fields)).ThenByDescending(l => l.Collectors.Count).ThenByDescending(l => l.Rules.Count).ToList();
    }

    public QualityProfile Profile { get; }

    public TemplateCollector Templates { get; }

    public VolumeCollector Volume { get; }

    public ServiceCollector Services { get; }

    public FieldCollector Fields { get; }

    public IdentifierCollector Identifiers { get; }

    public OperationSampler Sampler { get; }

    public long Records { get; private set; }

    /// <summary>Records that Log Detective did not understand or read completely, by the reason.</summary>
    public Dictionary<ParseProblem, long> Problems { get; } = [];

    public long Timeouts => _reading.Timeouts;

    /// <summary>A batch of records with the verdicts of all rules that judge records on their own.</summary>
    internal sealed record Batch(IReadOnlyList<QualityRecord> Records, IReadOnlyList<RuleTally?> Tallies, IReadOnlyList<Exception?> Failures);

    /// <summary>Can be called by several threads at once.</summary>
    public Batch Examine(IReadOnlyList<LogEntry> entries, CancellationToken cancellationToken)
    {
        var records = new List<QualityRecord>(entries.Count);
        foreach (var entry in entries)
        {
            var record = new QualityRecord(entry, _reading);
            if ((_service is null || _service.Equals(record.Service, StringComparison.OrdinalIgnoreCase)) &&
                (_version is null || _version.Equals(record[FieldRole.Version], StringComparison.OrdinalIgnoreCase)))
            {
                records.Add(record);
            }
        }

        var tallies = new RuleTally?[_runs.Count];
        var failures = new Exception?[_runs.Count];
        for (var r = 0; r < _runs.Count; r++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_runs[r] is not { Context.Judgement: { } judge, Problem: null } run)
            {
                continue;
            }

            var tally = new RuleTally(run.Context, isPart: true);
            try
            {
                foreach (var record in records)
                {
                    tally.Add(record, judge(record));
                }

                tallies[r] = tally;
            }
            catch (Exception ex)
            {
                // One faulty rule must not stop the others.
                failures[r] = ex;
            }
        }

        return new Batch(records, tallies, failures);
    }

    /// <summary>Batches must arrive in the order of their records, one at a time.</summary>
    public void Add(Batch batch)
    {
        foreach (var record in batch.Records)
        {
            record.Index = Records++;
            if (record.Entry.ParseProblem != ParseProblem.None)
            {
                Problems[record.Entry.ParseProblem] = Problems.GetValueOrDefault(record.Entry.ParseProblem) + 1;
            }

            Templates.Observe(record);
        }

        if (batch.Records.Count < SmallBatch)
        {
            foreach (var lane in _lanes)
            {
                Work(lane, batch.Records);
            }
        }
        else
        {
            Parallel.ForEach(Partitioner.Create(_lanes, EnumerablePartitionerOptions.NoBuffering), new ParallelOptions { MaxDegreeOfParallelism = MaxLanes }, lane => Work(lane, batch.Records));
        }

        for (var r = 0; r < _runs.Count; r++)
        {
            if (batch.Failures[r] is { } failure)
            {
                _runs[r].Problem ??= "The rule failed: " + SensitiveDataDetector.Mask(failure.Message);
            }
            else if (batch.Tallies[r] is { Applicable: > 0 } or { Unknown: > 0 })
            {
                _runs[r].Tally!.Merge(batch.Tallies[r]!);
            }
        }
    }

    private static void Work(Lane lane, IReadOnlyList<QualityRecord> records)
    {
        foreach (var record in records)
        {
            foreach (var collector in lane.Collectors)
            {
                collector.Observe(record);
            }

            foreach (var run in lane.Rules)
            {
                if (run.Problem is null)
                {
                    JudgeInOrder(run, record);
                }
            }
        }
    }

    private static void JudgeInOrder(Run run, QualityRecord record)
    {
        try
        {
            run.Tally!.Add(record, run.Context.OrderedJudgement!(record));
        }
        catch (Exception ex)
        {
            run.Problem = "The rule failed: " + SensitiveDataDetector.Mask(ex.Message);
        }
    }

    /// <summary>The conclusions of all rules about the records so far. Does not change anything, so more records can follow.</summary>
    /// <param name="withOperations">False leaves out the engines that compare several records; they take the most time.</param>
    public (IReadOnlyList<RuleMeasurement> Rules, OperationFacts? Operations) Conclude(bool isSample, bool withOperations, CancellationToken cancellationToken)
    {
        OperationFacts? operations = null;
        var facts = new QualityFacts(Records, isSample, () => operations ??= withOperations
            ? _operations.Analyze(Sampler, Services.Services, _reading, _workspace, cancellationToken)
            : OperationFacts.None("Operations are put together when all records were read."));
        var measurements = new RuleMeasurement[_runs.Count];
        try
        {
            // The rules only read here. The engines behind the facts take the most time and start with the first rule that asks.
            Parallel.For(0, _runs.Count, new ParallelOptions { MaxDegreeOfParallelism = MaxLanes, CancellationToken = cancellationToken }, r => measurements[r] = Conclude(_runs[r], facts, isSample));
        }
        catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is OperationCanceledException))
        {
            throw new OperationCanceledException(cancellationToken);
        }

        return (measurements, operations);
    }

    /// <summary>A masked copy of the record. The whole text is masked before it is shortened, because half a secret is not recognised.</summary>
    public QualityEvidence Evidence(LogEntry entry, string? note) => new(
        entry.SourceId, _reading.SourceNames.GetValueOrDefault(entry.SourceId, entry.SourceId), entry.RecordId, entry.OriginalRecordId, entry.Timestamp, entry.ServiceName,
        entry.SeverityText ?? (entry.Severity == LogSeverity.Unknown ? null : entry.Severity.ToString()), MaskText(entry.RawRecord ?? entry.Body, _options.EvidenceLength), note);

    public string SourceName(string id) => _reading.SourceNames.GetValueOrDefault(id, id);

    public string MaskText(string text, int length)
    {
        var isLong = text.Length > MaxSearchedText;
        var masked = _masker.Apply(_reading.Scanner.Hide(isLong ? text[..MaxSearchedText] : text)) ?? string.Empty;
        return masked.Length > length ? masked[..length] + "…" : isLong ? masked + "…" : masked;
    }

    /// <summary>An example of the value of a field, or a mask when its name says that it is confidential.</summary>
    public string? ExampleOf(LogEntry entry, FieldNode node, int length = 80)
    {
        if (FieldReader.ReadValue(entry, node) is not { } value)
        {
            return null;
        }

        var masked = node.Sensitive is not null ? SensitiveDataMasker.Mask : _masker.ApplyToValue(MaskText(value, int.MaxValue), node.Name) as string ?? SensitiveDataMasker.Mask;
        return masked.Length > length ? masked[..length] + "…" : masked;
    }

    private static RuleMeasurement Conclude(Run run, QualityFacts facts, bool isSample)
    {
        if (!run.IsEnabled)
        {
            return new RuleMeasurement(run.Info, RuleStatus.Disabled, "The profile switches this rule off.", null, false, null);
        }

        if (run.Problem is { } problem)
        {
            return new RuleMeasurement(run.Info, RuleStatus.Failed, problem, null, false, null);
        }

        if (run.Context.Conclusion is { } conclude)
        {
            RuleResult result;
            try
            {
                result = conclude(facts);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new RuleMeasurement(run.Info, RuleStatus.Failed, "The rule failed: " + SensitiveDataDetector.Mask(ex.Message), null, false, null);
            }

            return result.Tally is { Applicable: > 0 } own
                ? new RuleMeasurement(run.Info, RuleStatus.Evaluated, null, own, result.IsEstimated || isSample, result.Observation)
                : new RuleMeasurement(run.Info, result.IsUnavailable ? RuleStatus.Unavailable : RuleStatus.NotApplicable, result.Reason ?? "Nothing in these logs is of the kind that the rule is about.", null, false, null);
        }

        return run.Tally switch
        {
            { Applicable: > 0 } tally => new RuleMeasurement(run.Info, RuleStatus.Evaluated, null, tally, isSample, null),
            { Unknown: > 0 } => new RuleMeasurement(run.Info, RuleStatus.Unavailable, run.Info.UnavailableReason, null, false, null),
            _ => new RuleMeasurement(run.Info, RuleStatus.NotApplicable, "Nothing in these logs is of the kind that the rule is about.", null, false, null),
        };
    }

    private T Share<T>(Func<T> create)
        where T : class, IRecordCollector => (T)Share(typeof(T), create);

    private IRecordCollector Share(Type type, Func<IRecordCollector> create)
    {
        if (!_shared.TryGetValue(type, out var collector))
        {
            _shared[type] = collector = create();
            _collectors.Add(collector);
        }

        return collector;
    }

    private sealed class Run(QualityRuleInfo info, QualityRuleContext context, bool isEnabled, HashSet<IRecordCollector> used)
    {
        public HashSet<IRecordCollector> Used => used;

        public QualityRuleInfo Info => info;

        public QualityRuleContext Context => context;

        public bool IsEnabled => isEnabled;

        public RuleTally? Tally { get; set; }

        public string? Problem { get; set; }
    }
}

/// <summary>What one rule measured, before it is scored.</summary>
internal sealed record RuleMeasurement(QualityRuleInfo Rule, RuleStatus Status, string? Reason, RuleTally? Tally, bool IsEstimated, string? Observation);
