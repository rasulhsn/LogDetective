using System.Runtime.CompilerServices;
using LogDetective.Application.Common;
using LogDetective.Application.Masking;
using LogDetective.Application.Queries;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogDetective.Application.Tests;

public class QueryOrchestratorTests
{
    private static QueryOrchestrator Create(params FakeConnector[] connectors) =>
        new(new ConnectorRegistry(connectors), new QueryPlanner(),
            new QueryExecutionOptions { BatchSize = 10, MaxConcurrentSources = 2 },
            new SensitiveDataMasker(), NullLogger<QueryOrchestrator>.Instance);

    private static async Task<List<QueryEvent>> RunAsync(QueryOrchestrator orchestrator, IReadOnlyList<LogSource> sources, LogQuery query, CancellationToken ct = default)
    {
        var events = new List<QueryEvent>();
        await foreach (var e in orchestrator.ExecuteAsync(sources, query, ct))
        {
            events.Add(e);
        }

        return events;
    }

    [Fact]
    public async Task Streams_all_records_and_completes()
    {
        var connector = new FakeConnector(FakeConnector.DefaultProviderId, (id, _, ct) => FakeConnector.Generate(id, 25, cancellationToken: ct));
        var events = await RunAsync(Create(connector), [TestData.Source("a")], new LogQuery());

        Assert.Equal(25, events.OfType<EntriesReceived>().Sum(e => e.Entries.Count));
        Assert.Single(events.OfType<SourceStarted>());
        Assert.Single(events.OfType<SourceCompleted>());
        var done = Assert.IsType<QueryCompleted>(events[^1]);
        Assert.Equal(25, done.TotalRecords);
        Assert.False(done.IsPartial);
    }

    [Fact]
    public async Task A_hostile_regular_expression_is_abandoned_and_the_result_marked_incomplete()
    {
        static async IAsyncEnumerable<LogEntry> Entries()
        {
            yield return TestData.Entry(new string('a', 60) + "!");
            yield return TestData.Entry("aa");
            await Task.CompletedTask;
        }

        // The lookahead needs the backtracking engine, where the nested repetition would run for years.
        var connector = new FakeConnector(FakeConnector.DefaultProviderId, (_, _, _) => Entries());
        var events = await RunAsync(Create(connector), [TestData.Source("a")], new LogQuery { SearchText = "^(?=a)(a+)+$", SearchMode = SearchMode.Regex });

        var done = Assert.IsType<QueryCompleted>(events[^1]);
        Assert.Equal(1, done.TotalRecords);
        Assert.True(done.RegexTimeouts > 0);
        Assert.True(done.IsPartial);
    }

    [Fact]
    public async Task A_failing_source_does_not_stop_other_sources()
    {
        var good = new FakeConnector("good", (id, _, ct) => FakeConnector.Generate(id, 30, cancellationToken: ct));
        var bad = new FakeConnector("bad", (id, _, ct) => FakeConnector.Generate(id, 30, failAfter: 5, cancellationToken: ct));

        var events = await RunAsync(Create(good, bad), [TestData.Source("g", "good"), TestData.Source("b", "bad")], new LogQuery());

        var failed = Assert.Single(events.OfType<SourceFailed>());
        Assert.Equal("b", failed.SourceId);
        Assert.Equal(SourceErrorCategory.SourceUnavailable, failed.Category);
        Assert.Equal(30, events.OfType<EntriesReceived>().Where(e => e.SourceId == "g").Sum(e => e.Entries.Count));
        var done = Assert.IsType<QueryCompleted>(events[^1]);
        Assert.Equal(1, done.FailedSources);
        Assert.True(done.IsPartial);
    }

    [Fact]
    public async Task Max_results_bounds_memory_and_marks_result_partial()
    {
        var a = new FakeConnector("a", (id, _, ct) => FakeConnector.Generate(id, 10_000, cancellationToken: ct));
        var b = new FakeConnector("b", (id, _, ct) => FakeConnector.Generate(id, 10_000, cancellationToken: ct));

        var events = await RunAsync(Create(a, b), [TestData.Source("a", "a"), TestData.Source("b", "b")], new LogQuery { MaxResults = 50 });

        Assert.Equal(50, events.OfType<EntriesReceived>().Sum(e => e.Entries.Count));
        var done = Assert.IsType<QueryCompleted>(events[^1]);
        Assert.True(done.LimitReached);
        Assert.Empty(events.OfType<SourceFailed>());
    }

    [Fact]
    public async Task Records_read_before_another_source_reaches_the_limit_are_delivered()
    {
        var waiting = new TaskCompletionSource();
        var slow = new FakeConnector("slow", (id, _, ct) => TenThenWaitAsync(id, waiting, ct));
        var fast = new FakeConnector("fast", (id, _, ct) => AfterAsync(waiting.Task, id, ct));

        var events = await RunAsync(Create(slow, fast), [TestData.Source("s", "slow"), TestData.Source("f", "fast")], new LogQuery { MaxResults = 50 });

        Assert.Equal(10, events.OfType<EntriesReceived>().Where(e => e.SourceId == "s").Sum(e => e.Entries.Count));
        Assert.Equal(50, events.OfType<EntriesReceived>().Sum(e => e.Entries.Count));
        Assert.Equal(10, events.OfType<SourceCompleted>().Single(e => e.SourceId == "s").RecordCount);
    }

    [Fact]
    public async Task Records_read_before_a_failure_are_delivered()
    {
        var bad = new FakeConnector("bad", (id, _, ct) => FakeConnector.Generate(id, 30, failAfter: 5, cancellationToken: ct));

        var events = await RunAsync(Create(bad), [TestData.Source("b", "bad")], new LogQuery());

        var failed = Assert.Single(events.OfType<SourceFailed>());
        Assert.Equal(failed.RecordsReceived, events.OfType<EntriesReceived>().Sum(e => e.Entries.Count));
        Assert.True(failed.RecordsReceived > 0);
    }

    private static async IAsyncEnumerable<LogEntry> TenThenWaitAsync(string id, TaskCompletionSource waiting, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var entry in FakeConnector.Generate(id, 10, cancellationToken: ct))
        {
            yield return entry;
        }

        waiting.SetResult();
        await Task.Delay(Timeout.Infinite, ct);
    }

    private static async IAsyncEnumerable<LogEntry> AfterAsync(Task start, string id, [EnumeratorCancellation] CancellationToken ct)
    {
        await start.WaitAsync(ct);
        await foreach (var entry in FakeConnector.Generate(id, 10_000, cancellationToken: ct))
        {
            yield return entry;
        }
    }

    [Fact]
    public async Task Local_post_filtering_applies_the_query()
    {
        var connector = new FakeConnector(FakeConnector.DefaultProviderId, (id, _, ct) => FakeConnector.Generate(id, 100,
            i => TestData.Entry(i % 10 == 0 ? $"payment failed {i}" : $"ok {i}", i % 10 == 0 ? LogSeverity.Error : LogSeverity.Information),
            cancellationToken: ct));

        var query = new LogQuery { SearchText = "PAYMENT", Severities = new HashSet<LogSeverity> { LogSeverity.Error } };
        var events = await RunAsync(Create(connector), [TestData.Source("a")], query);

        var entries = events.OfType<EntriesReceived>().SelectMany(e => e.Entries).ToList();
        Assert.Equal(10, entries.Count);
        Assert.All(entries, e => Assert.Contains("payment", e.Body));
        var completed = Assert.Single(events.OfType<SourceCompleted>());
        Assert.Equal(100, completed.ScannedCount);
    }

    [Fact]
    public async Task User_cancellation_stops_sources_and_reports_cancelled()
    {
        var connector = new FakeConnector(FakeConnector.DefaultProviderId, (id, _, ct) =>
            FakeConnector.Generate(id, 1_000_000, delayEach: TimeSpan.FromMilliseconds(1), cancellationToken: ct));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var events = await RunAsync(Create(connector), [TestData.Source("a")], new LogQuery(), cts.Token);

        Assert.Single(events.OfType<SourceCancelled>());
        Assert.True(Assert.IsType<QueryCompleted>(events[^1]).Cancelled);
    }

    [Fact]
    public async Task Source_timeout_is_reported_as_timeout_failure()
    {
        var connector = new FakeConnector(FakeConnector.DefaultProviderId, (id, _, ct) =>
            FakeConnector.Generate(id, 1_000_000, delayEach: TimeSpan.FromMilliseconds(5), cancellationToken: ct));

        var events = await RunAsync(Create(connector), [TestData.Source("a")], new LogQuery { Timeout = TimeSpan.FromMilliseconds(100) });

        var failed = Assert.Single(events.OfType<SourceFailed>());
        Assert.Equal(SourceErrorCategory.Timeout, failed.Category);
        Assert.True(failed.IsRetryable);
    }

    [Fact]
    public async Task Unknown_provider_is_reported_not_thrown()
    {
        var events = await RunAsync(Create(), [TestData.Source("x", "missing")], new LogQuery());

        var failed = Assert.Single(events.OfType<SourceFailed>());
        Assert.Equal(SourceErrorCategory.UnsupportedQuery, failed.Category);
    }

    [Fact]
    public async Task Consumer_stopping_early_does_not_hang()
    {
        var connector = new FakeConnector(FakeConnector.DefaultProviderId, (id, _, ct) => FakeConnector.Generate(id, 1_000_000, cancellationToken: ct));
        var orchestrator = Create(connector);
        var received = 0;

        var run = Task.Run(async () =>
        {
            await foreach (var e in orchestrator.ExecuteAsync([TestData.Source("a")], new LogQuery { MaxResults = int.MaxValue }, CancellationToken.None))
            {
                if (e is EntriesReceived r && (received += r.Entries.Count) > 100)
                {
                    break;
                }
            }
        });

        Assert.Same(run, await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10))));
        await run;
    }

    [Fact]
    public async Task Remote_source_receives_only_supported_conditions()
    {
        var capabilities = new LogSourceCapabilities
        {
            SupportsTimeFiltering = true,
            SupportsFullTextSearch = true,
            SupportsRegex = false,
        };
        var connector = new FakeConnector("remote", (id, _, ct) => FakeConnector.Generate(id, 5,
            i => TestData.Entry(i == 0 ? "match-x" : "other", timestamp: DateTimeOffset.UtcNow), cancellationToken: ct), capabilities);

        var query = new LogQuery
        {
            From = DateTimeOffset.UtcNow.AddHours(-1),
            SearchText = "match-.",
            SearchMode = SearchMode.Regex,
        };
        var events = await RunAsync(Create(connector), [TestData.Source("r", "remote")], query);

        Assert.NotNull(connector.LastQuery!.From);
        Assert.Null(connector.LastQuery.SearchText);
        var plan = Assert.Single(events.OfType<SourceStarted>()).Plan;
        Assert.Equal(QueryExecutionMode.Hybrid, plan.Mode);
        Assert.Equal(QuerySupport.PartiallySupported, plan.Support);
        Assert.Single(events.OfType<EntriesReceived>().SelectMany(e => e.Entries));
    }
}
