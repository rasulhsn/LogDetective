using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using LogDetective.Application.Masking;
using LogDetective.Application.Quality.Records;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Application.Quality.Statistics;
using LogDetective.Application.Queries;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.Logging;

namespace LogDetective.Application.Quality;

/// <summary>What to analyze.</summary>
public sealed record QualityRequest
{
    /// <summary>Sources, correlation rules, clocks and patterns that the engines need.</summary>
    public required Workspace Workspace { get; init; }

    public required QualityProfile Profile { get; init; }

    /// <summary>For people: "all sources", "result of the search".</summary>
    public required string Description { get; init; }

    /// <summary>Records in memory. Null: <see cref="Sources"/> are read.</summary>
    public IReadOnlyList<LogEntry>? Records { get; init; }

    /// <summary>Why the records in memory are not complete, or null.</summary>
    public string? RecordsLimitation { get; init; }

    public IReadOnlyList<LogSource> Sources { get; init; } = [];

    /// <summary>Limits what is read from the sources: a period and filters.</summary>
    public LogQuery Query { get; init; } = new();

    /// <summary>Only records of this service.</summary>
    public string? Service { get; init; }

    /// <summary>Only records of this version of the application.</summary>
    public string? Version { get; init; }

    public QualityMode Mode { get; init; } = QualityMode.Full;

    /// <summary>For <see cref="QualityMode.Sample"/>, from 0 to 1.</summary>
    public double SampleShare { get; init; } = 0.1;

    /// <summary>For <see cref="QualityMode.Quick"/>: records per source.</summary>
    public int QuickRecords { get; init; } = 20_000;
}

/// <param name="Preview">A result about the records so far, from time to time.</param>
public sealed record QualityProgress(long RecordsRead, long RecordsAnalyzed, long Bytes, string? Source, QualityAnalysis? Preview);

/// <summary>Reads records once and lets every rule of a profile judge them.</summary>
public sealed class LogQualityAnalyzer(
    IEnumerable<ILogQualityRule> rules, QueryOrchestrator orchestrator, OperationAnalyzer operations, SensitiveDataMasker masker, QualityOptions options, TimeProvider time, ILogger<LogQualityAnalyzer> logger)
{
    private const int SampleSteps = 10_000;

    /// <summary>All rules, whatever a profile makes of them.</summary>
    public IReadOnlyList<ILogQualityRule> Rules { get; } = rules.OrderBy(r => r.Info.Category).ThenBy(r => r.Info.Id, StringComparer.Ordinal).ToList();

    private IReadOnlyDictionary<string, QualityRuleInfo>? _infos;

    public IReadOnlyDictionary<string, QualityRuleInfo> Infos => _infos ??= Rules.ToDictionary(r => r.Info.Id, r => r.Info, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Analyzes the records of a request. When it is cancelled after records were read, the result covers those records and
    /// says so.
    /// </summary>
    /// <exception cref="FormatException">A setting of the profile is not valid.</exception>
    /// <exception cref="OperationCanceledException">Cancelled before the first record.</exception>
    public async Task<QualityAnalysis> AnalyzeAsync(QualityRequest request, IProgress<QualityProgress>? progress, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var started = time.GetUtcNow();
        var pass = CreatePass(request);
        var input = new Input(request);
        var isCancelled = false;
        try
        {
            // Batches are examined by several threads and joined in their original order, so the result is always the same.
            var queue = Channel.CreateBounded<Task<QualityPass.Batch>>(new BoundedChannelOptions(Math.Max(1, options.Workers)) { SingleReader = true, SingleWriter = true });
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var reading = Task.Run(() => ReadAsync(request, input, pass, queue.Writer, stop.Token), CancellationToken.None);
            try
            {
                var lastReport = watch.Elapsed;
                var lastPreview = TimeSpan.Zero;
                await foreach (var next in queue.Reader.ReadAllAsync(stop.Token))
                {
                    pass.Add(await next);
                    if (progress is null || watch.Elapsed - lastReport < TimeSpan.FromMilliseconds(200))
                    {
                        continue;
                    }

                    lastReport = watch.Elapsed;
                    QualityAnalysis? preview = null;
                    if (pass.Records > 0 && lastReport - lastPreview >= options.PreviewInterval)
                    {
                        preview = Conclude(pass, request, input, isComplete: false, withOperations: false, stop.Token) with { StartedAt = started, Duration = lastReport };
                        lastPreview = watch.Elapsed;
                    }

                    progress.Report(new QualityProgress(input.Read, pass.Records, pass.Volume.Sizes.Sum, input.Current, preview));
                }
            }
            finally
            {
                await stop.CancelAsync();
                try
                {
                    await reading;
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    // Expected: the reader was told to stop.
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && pass.Records > 0)
        {
            isCancelled = true;
            input.Limitations.Enqueue($"The analysis was cancelled after {pass.Records:N0} records. Records that follow, and checks that compare whole operations, are missing.");
        }

        var result = Conclude(pass, request, input, isComplete: !isCancelled, withOperations: !isCancelled, isCancelled ? CancellationToken.None : cancellationToken);
        foreach (var failed in result.Rules.Where(r => r.Status == RuleStatus.Failed))
        {
            logger.LogWarning("Quality rule {Rule} failed: {Reason}", failed.RuleId, failed.Reason);
        }

        return result with { StartedAt = started, Duration = watch.Elapsed };
    }

    /// <summary>Starts an analysis that receives its records step by step, for a live tail.</summary>
    public QualitySession StartSession(QualityRequest request) =>
        new(CreatePass(request), (pass, read, withOperations, token) =>
            Conclude(pass, request, new Input(request) { Read = read }, isComplete: true, withOperations, token), options, time);

    /// <summary>
    /// Judges an existing result with other weights. Returns null when the profiles measure differently, so the records have
    /// to be read again.
    /// </summary>
    public QualityAnalysis? Rescore(QualityAnalysis analysis, QualityProfile previous, QualityProfile profile)
    {
        if (QualityProfiles.MeasurementKey(previous) != QualityProfiles.MeasurementKey(profile))
        {
            return null;
        }

        var measured = analysis.Rules.Select(r => r.Status is RuleStatus.Finding or RuleStatus.Passed ? r with { Status = RuleStatus.Evaluated } : r).ToList();
        var (score, judged) = QualityScorer.Score(measured, Infos, profile, analysis.Records, analysis.Foreign);
        return analysis with
        {
            ProfileId = profile.Id, ProfileName = profile.Name, ProfileFingerprint = QualityProfiles.Fingerprint(profile), Score = score, Rules = judged,
            Services = QualityAnalysisBuilder.Scores(analysis.Services.Select(s => (s.Service, s.Records, s.IsNamed, s.Foreign)), judged, Infos, profile),
        };
    }

    private QualityPass CreatePass(QualityRequest request) => 
        new(Rules, request.Profile, options with { EvidenceLimit = options.EvidenceLimit ?? Math.Clamp(request.Workspace.Quality.EvidenceLimit, 1, QualityOptions.MaxEvidenceLimit) }, masker, operations, request.Workspace, request.Records is not null && masker.IsEnabled, request.Service, request.Version);

    private QualityAnalysis Conclude(QualityPass pass, QualityRequest request, Input input, bool isComplete, bool withOperations, CancellationToken cancellationToken)
    {
        var isSample = request.Mode is QualityMode.Quick or QualityMode.Sample;
        var (measurements, facts) = pass.Conclude(isSample, withOperations, cancellationToken);
        var limitations = input.Limitations.Concat(LimitationsOf(pass, facts)).ToList();
        if (request.Records is not null && masker.IsEnabled)
        {
            limitations.Add("Masking is on, so confidential values in the loaded records were already replaced. Analyze the sources to find them.");
        }

        var scope = new AnalyzedScope
        {
            Description = request.Description, Service = request.Service, Version = request.Version, Mode = request.Mode, RecordsRead = input.Read,
            Sources = request.Records is null ? request.Sources.Select(s => s.Name).ToList() : pass.Volume.Sources.Keys.Select(pass.SourceName).Order(StringComparer.OrdinalIgnoreCase).ToList(),
            From = request.Records is null ? request.Query.From : null, To = request.Records is null ? request.Query.To : null,
            SampleShare = request.Mode == QualityMode.Sample ? request.SampleShare : input.Read == 0 ? 1 : (double)pass.Records / input.Read,
        };
        return QualityAnalysisBuilder.Build(pass, measurements, Infos, scope, limitations, isComplete && !input.IsPartial);
    }

    private IEnumerable<string> LimitationsOf(QualityPass pass, OperationFacts? facts)
    {
        foreach (var (problem, count) in pass.Problems.OrderBy(p => p.Key))
        {
            var text = problem switch
            {
                ParseProblem.SizeLimit => $"{count:N0} records are longer than Log Detective reads. Their end was not checked; this is a limit of the application, not of the logs.",
                ParseProblem.OtherFormat => $"{count:N0} records do not fit the log format of their source. Check the format in the Source Manager; their content was not judged.",
                ParseProblem.InvalidContent => $"{count:N0} records are damaged. Only the rule for damaged records counts them.",
                _ => null,
            };
            if (text is not null)
            {
                yield return text;
            }
        }

        if (facts?.IsSample == true)
        {
            yield return $"Checks of whole operations used about one in {pass.Sampler.Divisor:N0} operations, so that they fit into memory. Their numbers are estimates.";
        }

        if (pass.Fields.Dropped > 0 || pass.Fields.Fields.Count >= Collectors.FieldCollector.MaxFields)
        {
            yield return $"There are more than {Collectors.FieldCollector.MaxFields:N0} different field names. The others are not listed.";
        }

        if (pass.Identifiers.IsLimited)
        {
            yield return $"There are more than {Collectors.IdentifierCollector.MaxIdentifiers:N0} different identifiers. Checks of identifiers used the first ones.";
        }

        if (pass.Templates.Unassigned > 0)
        {
            yield return $"{pass.Templates.Unassigned:N0} messages were not assigned to a pattern, because there are too many patterns.";
        }

        if (pass.Timeouts > 0)
        {
            yield return $"A pattern of the profile took too long for {pass.Timeouts:N0} texts. They count as not matching.";
        }

        if (pass.Volume.EstimatedSizes > 0)
        {
            yield return "Some sources do not deliver the original text. Sizes are derived from the fields, and checks of the original text are not possible there.";
        }
    }

    private async Task ReadAsync(QualityRequest request, Input input, QualityPass pass, ChannelWriter<Task<QualityPass.Batch>> writer, CancellationToken cancellationToken)
    {
        Exception? failure = null;
        try
        {
            await foreach (var batch in BatchesAsync(request, input, cancellationToken))
            {
                await writer.WaitToWriteAsync(cancellationToken);
                await writer.WriteAsync(Task.Run(() => pass.Examine(batch, cancellationToken), cancellationToken), cancellationToken);
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            writer.TryComplete(failure);
        }
    }

    private async IAsyncEnumerable<List<LogEntry>> BatchesAsync(QualityRequest request, Input input, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var batch = new List<LogEntry>(options.BatchSize);
        await foreach (var entries in SourceAsync(request, input, cancellationToken))
        {
            foreach (var entry in entries)
            {
                input.Read++;
                if (!input.Wants(entry))
                {
                    continue;
                }

                batch.Add(entry);
                if (batch.Count == options.BatchSize)
                {
                    yield return batch;
                    batch = new List<LogEntry>(options.BatchSize);
                }
            }
        }

        if (batch.Count > 0)
        {
            yield return batch;
        }
    }

    private async IAsyncEnumerable<IReadOnlyList<LogEntry>> SourceAsync(QualityRequest request, Input input, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (request.Records is { } records)
        {
            foreach (var part in (request.Mode == QualityMode.Quick ? records.Take(request.QuickRecords) : records).Chunk(options.BatchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return part;
            }

            yield break;
        }

        // One source after the other: the order of the records, and with it the result, is then the same in every run.
        foreach (var source in request.Sources)
        {
            input.Current = source.Name;
            var query = request.Query with { MaxResults = request.Mode == QualityMode.Quick ? request.QuickRecords : int.MaxValue };
            await foreach (var item in orchestrator.ExecuteAsync([source], query, applyMasking: false, cancellationToken))
            {
                switch (item)
                {
                    case EntriesReceived received:
                        yield return received.Entries;
                        break;
                    case SourceFailed failed:
                        input.IsPartial = true;
                        input.Limitations.Enqueue($"{source.Name} could not be read to the end: {failed.Message} {(failed.RecordsReceived == 0 ? "None of its records were analyzed." : $"Its first {failed.RecordsReceived:N0} records were analyzed.")}");
                        break;
                    case SourceCompleted { PartialReasons.Count: > 0 } completed:
                        input.IsPartial = true;
                        foreach (var reason in completed.PartialReasons)
                        {
                            input.Limitations.Enqueue($"{source.Name}: {reason}");
                        }

                        break;
                    case QueryCompleted { LimitReached: true }:
                        input.Limitations.Enqueue($"{source.Name}: only the first {request.QuickRecords:N0} records were analyzed.");
                        break;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>What was read so far. Only the reading thread changes it.</summary>
    private sealed class Input
    {
        private readonly ulong _threshold;

        public Input(QualityRequest request)
        {
            _threshold = request.Mode == QualityMode.Sample ? (ulong)Math.Clamp(request.SampleShare * SampleSteps, 1, SampleSteps) : SampleSteps;
            if (request.RecordsLimitation is { } limitation)
            {
                Limitations.Enqueue(limitation);
                IsPartial = true;
            }

            if (request.Mode == QualityMode.Sample)
            {
                Limitations.Enqueue($"A sample of about {request.SampleShare:P0} of the operations was analyzed. The choice depends only on the identifiers, so it is the same in every run.");
            }
        }

        public long Read { get; set; }

        public string? Current { get; set; }

        public bool IsPartial { get; set; }

        /// <summary>Read while the reader still adds to it.</summary>
        public ConcurrentQueue<string> Limitations { get; } = new();

        /// <summary>All records of one operation are chosen or none, so a sample does not tear operations apart.</summary>
        public bool Wants(LogEntry entry) =>
            _threshold == SampleSteps || StableHash.Of(entry.CorrelationId ?? entry.TraceId ?? $"{entry.SourceId}/{entry.RecordId}") % SampleSteps < _threshold;
    }
}
