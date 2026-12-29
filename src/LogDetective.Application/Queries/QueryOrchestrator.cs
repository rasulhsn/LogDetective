using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Masking;
using LogDetective.Application.Search;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using Microsoft.Extensions.Logging;

namespace LogDetective.Application.Queries;

/// <summary>
/// Executes a unified query against one or more sources (sections 12.2 and 19):
/// plans each source, runs them under a concurrency limit, applies local post-filtering, and streams
/// batches through a bounded channel (backpressure). One failing source never stops the others.
/// </summary>
public sealed class QueryOrchestrator(
    ConnectorRegistry registry,
    QueryPlanner planner,
    QueryExecutionOptions options,
    SensitiveDataMasker masker,
    ILogger<QueryOrchestrator> logger)
{
    public IReadOnlyList<PlannedQuery> Plan(IEnumerable<LogSource> sources, LogQuery query) =>
        sources.Select(source => PlanFor(source, query)).ToList();

    /// <summary>Runs a query and delivers records with sensitive values masked according to the user's settings.</summary>
    public IAsyncEnumerable<QueryEvent> ExecuteAsync(
        IReadOnlyList<LogSource> sources, LogQuery query, CancellationToken cancellationToken) =>
        ExecuteAsync(sources, query, applyMasking: true, cancellationToken);

    /// <summary>
    /// Without masking, for engines that evaluate more conditions on the original values. They must mask what they return.
    /// </summary>
    internal async IAsyncEnumerable<QueryEvent> ExecuteAsync(
        IReadOnlyList<LogSource> sources,
        LogQuery query,
        bool applyMasking,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var channel = Channel.CreateBounded<QueryEvent>(new BoundedChannelOptions(options.ChannelCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var consumerGone = new CancellationTokenSource();
        using var gate = new SemaphoreSlim(Math.Max(1, options.MaxConcurrentSources));
        var run = new RunContext(channel.Writer, gate, runCts, consumerGone.Token, cancellationToken, query.MaxResults, applyMasking && masker.IsEnabled);

        var tasks = sources.Select(source => Task.Run(() => RunSourceAsync(source, query, run))).ToArray();
        var all = Task.WhenAll(tasks);
        _ = all.ContinueWith(
            _ => channel.Writer.TryComplete(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        var completedNormally = false;
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(CancellationToken.None))
            {
                yield return item;
            }

            completedNormally = true;
        }
        finally
        {
            if (!completedNormally)
            {
                // The consumer stopped early: stop every producer and unblock pending writes.
                await runCts.CancelAsync();
                await consumerGone.CancelAsync();
                while (channel.Reader.TryRead(out _))
                {
                }
            }

            await all;
        }

        yield return new QueryCompleted(
            run.Total,
            run.LimitReached,
            cancellationToken.IsCancellationRequested,
            run.Failed,
            stopwatch.Elapsed)
        {
            RegexTimeouts = run.RegexTimeouts,
            PartialSources = run.PartialSources,
        };
    }

    private PlannedQuery PlanFor(LogSource source, LogQuery query)
    {
        if (!registry.TryGet(source.ProviderId, out var connector))
        {
            return new PlannedQuery(
                new QueryPlan
                {
                    SourceId = source.Id,
                    Mode = QueryExecutionMode.Local,
                    Support = QuerySupport.Unsupported,
                    UnsupportedReasons = [$"No connector is available for provider '{source.ProviderId}'."],
                },
                query,
                query);
        }

        return planner.Plan(source.Id, connector.Capabilities, query);
    }

    private async Task RunSourceAsync(LogSource source, LogQuery query, RunContext run)
    {
        long received = 0;
        long scanned = 0;
        var stopwatch = Stopwatch.StartNew();
        var planned = PlanFor(source, query);
        LocalQueryFilter? filter = null;
        var batch = new List<LogEntry>(options.BatchSize);
        var partial = new ConcurrentQueue<string>();

        // Each source has its own token: a failure or timeout here never cancels the other sources.
        using var sourceCts = CancellationTokenSource.CreateLinkedTokenSource(run.RunToken);
        if (query.Timeout is { } timeout)
        {
            sourceCts.CancelAfter(timeout);
        }

        var token = sourceCts.Token;
        try
        {
            await run.Gate.WaitAsync(token);
            try
            {
                await run.Writer.WriteAsync(new SourceStarted(source.Id, source.Name, planned.Plan), token);

                if (!planned.CanExecute)
                {
                    throw new LogSourceException(
                        SourceErrorCategory.UnsupportedQuery,
                        string.Join(" ", planned.Plan.UnsupportedReasons));
                }

                var connector = registry.Get(source.ProviderId);
                var configErrors = connector.ValidateConfiguration(source.Configuration);
                if (configErrors.Count > 0)
                {
                    throw new LogSourceException(SourceErrorCategory.Configuration, string.Join(" ", configErrors));
                }

                filter = planned.Plan.RequiresLocalPostFiltering
                    ? LocalQueryFilter.Compile(planned.LocalResidual)
                    : null;

                var lastFlush = Stopwatch.StartNew();

                var records = connector is IPartialReadConnector reader
                    ? reader.QueryAsync(source.Id, source.Configuration, planned.RemoteQuery, partial.Enqueue, token)
                    : connector.QueryAsync(source.Id, source.Configuration, planned.RemoteQuery, token);
                await foreach (var entry in records)
                {
                    scanned++;
                    if (filter is not null && !filter.Matches(entry))
                    {
                        continue;
                    }

                    if (!run.TryReserve())
                    {
                        // Global limit reached: stop every source; the result is reported as partial.
                        run.SignalLimitReached();
                        break;
                    }

                    batch.Add(run.Mask ? masker.Apply(entry) : entry);
                    received++;

                    if (batch.Count >= options.BatchSize || lastFlush.Elapsed >= options.BatchInterval)
                    {
                        await run.Writer.WriteAsync(new EntriesReceived(source.Id, batch), token);
                        batch = new List<LogEntry>(options.BatchSize);
                        lastFlush.Restart();
                    }
                }

                await FinishAsync(Completed());
            }
            finally
            {
                run.Gate.Release();
            }
        }
        catch (OperationCanceledException) when (run.LimitReached && !run.UserToken.IsCancellationRequested)
        {
            await FinishAsync(Completed());
        }
        catch (OperationCanceledException) when (sourceCts.IsCancellationRequested && !run.RunToken.IsCancellationRequested)
        {
            run.MarkFailed();
            logger.LogWarning("Query on source {SourceId} timed out after {Elapsed}", source.Id, stopwatch.Elapsed);
            await FinishAsync(
                new SourceFailed(source.Id, source.Name, SourceErrorCategory.Timeout,
                    $"The query did not finish within {query.Timeout}.", true, received,
                    ErrorClassifier.SuggestAction(SourceErrorCategory.Timeout)));
        }
        catch (OperationCanceledException)
        {
            await FinishAsync(new SourceCancelled(source.Id, received));
        }
        catch (Exception ex)
        {
            run.MarkFailed();
            var (category, retryable) = ErrorClassifier.Classify(ex);
            logger.LogWarning(ex, "Query on source {SourceId} failed ({Category})", source.Id, category);
            await FinishAsync(
                new SourceFailed(source.Id, source.Name, category, SensitiveDataDetector.Mask(ex.Message), retryable,
                    received, ErrorClassifier.SuggestAction(category)));
        }
        finally
        {
            run.AddRegexTimeouts(filter?.RegexTimeouts ?? 0);
        }

        SourceCompleted Completed()
        {
            if (!partial.IsEmpty)
            {
                run.MarkPartial();
            }

            return new SourceCompleted(source.Id, received, scanned, stopwatch.Elapsed) { PartialReasons = [.. partial.Select(SensitiveDataDetector.Mask)] };
        }

        // However a source ends, the records it has already counted are delivered before the end is reported.
        async Task FinishAsync(QueryEvent end)
        {
            if (batch.Count > 0)
            {
                await run.WriteFinalAsync(new EntriesReceived(source.Id, batch));
                batch = [];
            }

            await run.WriteFinalAsync(end);
        }
    }

    private sealed class RunContext(
        ChannelWriter<QueryEvent> writer,
        SemaphoreSlim gate,
        CancellationTokenSource runCts,
        CancellationToken consumerGone,
        CancellationToken userToken,
        int maxResults,
        bool mask)
    {
        private long _total;
        private int _failed;
        private int _limitReached;
        private long _regexTimeouts;
        private int _partial;

        public ChannelWriter<QueryEvent> Writer => writer;

        public bool Mask => mask;

        public SemaphoreSlim Gate => gate;

        public CancellationToken RunToken { get; } = runCts.Token;

        public CancellationToken UserToken => userToken;

        public long Total => Interlocked.Read(ref _total);

        public long RegexTimeouts => Interlocked.Read(ref _regexTimeouts);

        public int Failed => Volatile.Read(ref _failed);

        public bool LimitReached => Volatile.Read(ref _limitReached) == 1;

        public bool TryReserve()
        {
            var value = Interlocked.Increment(ref _total);
            if (value <= maxResults)
            {
                return true;
            }

            Interlocked.Decrement(ref _total);
            return false;
        }

        public void SignalLimitReached()
        {
            if (Interlocked.Exchange(ref _limitReached, 1) == 0)
            {
                runCts.Cancel();
            }
        }

        public void MarkFailed() => Interlocked.Increment(ref _failed);

        public int PartialSources => Volatile.Read(ref _partial);

        public void MarkPartial() => Interlocked.Increment(ref _partial);

        public void AddRegexTimeouts(long count) => Interlocked.Add(ref _regexTimeouts, count);

        /// <summary>Writes a terminal event even after cancellation, unless the consumer has gone away.</summary>
        public async Task WriteFinalAsync(QueryEvent item)
        {
            try
            {
                await writer.WriteAsync(item, consumerGone);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ChannelClosedException)
            {
            }
        }
    }
}
