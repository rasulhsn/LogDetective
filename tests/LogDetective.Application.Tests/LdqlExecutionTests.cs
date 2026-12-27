using LogDetective.Application.Definitions;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Application.Masking;
using LogDetective.Application.Queries;
using LogDetective.Application.Sources;
using LogDetective.Domain.Fields;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogDetective.Application.Tests;

public class LdqlExecutionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private readonly SensitiveDataMasker _masker = new();
    private readonly WorkspaceDefinitions _definitions = new();
    private LogSourceCapabilities? _capabilities;
    private FakeConnector? _connector;
    private int _failAfter = -1;

    private sealed record Result(IReadOnlyList<LdqlColumn> Columns, List<LdqlRow> Rows, LdqlReport Report)
    {
        public object?[] Column(string name) => Rows.Select(r => r.Values[Columns.ToList().FindIndex(c => c.Name == name)]).ToArray();
    }

    private LdqlEngine Engine(params LogEntry[] entries)
    {
        _connector = new FakeConnector(FakeConnector.DefaultProviderId, (id, _, ct) => FakeConnector.Generate(id, entries.Length, i => entries[i], _failAfter, cancellationToken: ct), _capabilities);
        var orchestrator = new QueryOrchestrator(new ConnectorRegistry([_connector]), new QueryPlanner(), new QueryExecutionOptions { BatchSize = 7 }, _masker, NullLogger<QueryOrchestrator>.Instance);
        return new LdqlEngine(orchestrator, _definitions, _masker, TimeProvider.System);
    }

    private static async Task<Result> Run(LdqlEngine engine, string query, LdqlLimits? limits = null, params string[] sources)
    {
        IReadOnlyList<LdqlColumn> columns = [];
        var rows = new List<LdqlRow>();
        LdqlReport? report = null;
        await foreach (var e in engine.ExecuteAsync(query, [.. (sources.Length == 0 ? ["app"] : sources).Select(s => TestData.Source(s))], limits ?? new LdqlLimits(), CancellationToken.None))
        {
            switch (e)
            {
                case LdqlStarted s: columns = s.Plan.Columns; break;
                case LdqlRows r: rows.AddRange(r.Rows); break;
                case LdqlCompleted c: report = c.Report; break;
            }
        }

        return new Result(columns, rows, report!);
    }

    private static LogEntry At(double seconds, string body, string? id = null, LogSeverity level = LogSeverity.Information, string? service = null, params (string, object?)[] attributes) =>
        TestData.Entry(body, level, T0.AddSeconds(seconds), correlationId: id, service: service, attributes: attributes.ToDictionary(a => a.Item1, a => a.Item2));

    [Theory]
    [InlineData("level >= \"Error\"", 1)]
    [InlineData("level = \"err\"", 1)]
    [InlineData("message CONTAINS \"TIMEOUT\"", 1)]
    [InlineData("message = \"STARTED\"", 1)]
    [InlineData("message == \"STARTED\"", 0)]
    [InlineData("message NOT CONTAINS \"timeout\"", 2)]
    [InlineData("message MATCHES \"^st.*ed$\"", 1)]
    [InlineData("status >= 500", 1)]
    [InlineData("status = \"200\"", 1)]
    [InlineData("status != 200", 2)]
    [InlineData("NOT (status = 200)", 2)]
    [InlineData("status IS NULL", 1)]
    [InlineData("status IN (200, 503)", 2)]
    [InlineData("status BETWEEN 100 AND 299", 1)]
    [InlineData("order.sku STARTS WITH \"a\"", 1)]
    [InlineData("status / 2 + 1 > 101 AND status % 2 = 1", 1)]
    [InlineData("if(status > 300, \"bad\", \"good\") = \"bad\"", 1)]
    [InlineData("coalesce(status, 0) = 0", 1)]
    [InlineData("TRUE", 3)]
    public async Task Conditions(string condition, int expected)
    {
        var engine = Engine(
            At(0, "started", attributes: ("status", 200L)),
            At(1, "request timeout", level: LogSeverity.Error, attributes: [("status", "503"), ("order", new Dictionary<string, object?> { ["sku"] = "A1" })]),
            At(2, "other"));
        Assert.Equal(expected, (await Run(engine, "WHERE " + condition)).Rows.Count);
    }

    [Theory]
    [InlineData("WHERE level = \"Eror1\"", "not a level")]
    [InlineData("WHERE timestamp > \"yesterdayish\"", "not a time")]
    [InlineData("CORRELATE BY correlation_id WHERE duration > 500", "500ms")]
    [InlineData("WHERE message", "condition was expected")]
    [InlineData("WHERE lowr(message) = \"x\"", "Did you mean 'lower'")]
    [InlineData("WHERE count() > 1", "GROUP BY")]
    [InlineData("WHERE message MATCHES \"(\"", "regular expression")]
    [InlineData("WHERE message MATCHES service", "fixed text")]
    [InlineData("WHERE status = NULL", "IS NULL")]
    [InlineData("GROUP BY service WHERE cuont > 1", "Did you mean 'count'")]
    [InlineData("GROUP BY service CORRELATE BY trace_id", "log records")]
    [InlineData("SELECT service, host AS service", "used twice")]
    [InlineData("FROM ap WHERE a = 1", "Did you mean 'app'")]
    [InlineData("SEQUENCE BY trace_id NOT \"a\" THEN \"b\" FIND ANY", "cannot begin")]
    [InlineData("SEQUENCE BY trace_id OPTIONAL \"a\" FIND ANY", "required event")]
    [InlineData("SELECT substring(message)", "2 to 3")]
    [InlineData("GROUP BY service AGGREGATE percentile(status, 101)", "between 0 and 100")]
    public async Task Semantic_errors_are_found_before_anything_is_read(string query, string expected)
    {
        var engine = Engine(At(0, "x"));
        var analysis = engine.Analyze(query, [TestData.Source("app")]);
        Assert.False(analysis.IsValid);
        Assert.Contains(expected, string.Join("\n", analysis.Diagnostics));
        await Assert.ThrowsAsync<LdqlException>(() => Run(engine, query));
        Assert.Null(_connector!.LastQuery);
    }

    [Fact]
    public async Task Grouping_aggregates_filtering_and_sorting()
    {
        var engine = Engine(
            At(0, "a", service: "pay", attributes: ("ms", 10L)), At(1, "a", service: "pay", attributes: ("ms", 30L)),
            At(2, "a", service: "mail", attributes: ("ms", 5L)), At(3, "a", service: "pay"), At(4, "a", service: "web", attributes: ("ms", 1L)));
        var result = await Run(engine,
            "GROUP BY service AGGREGATE sum(ms) AS total, avg(ms) AS mean, percentile(ms, 50) AS p50, count(ms) AS n, max(timestamp) AS latest WHERE total >= 5 ORDER BY total DESC LIMIT 2");
        Assert.Equal(["service", "count", "total", "mean", "p50", "n", "latest"], result.Columns.Select(c => c.Name));
        Assert.Equal(["pay", "mail"], result.Column("service"));
        Assert.Equal([3L, 1L], result.Column("count"));
        Assert.Equal([40L, 5L], result.Column("total"));
        Assert.Equal([20d, 5d], result.Column("mean"));
        Assert.Equal([10d, 5d], result.Column("p50"));
        Assert.Equal(T0.AddSeconds(3), result.Column("latest")[0]);
        Assert.True(result.Report.IsComplete);
    }

    [Fact]
    public async Task Extracted_and_calculated_values_can_be_used_by_later_clauses()
    {
        var engine = Engine(At(0, "OrderId=42 done", attributes: ("payload", """{"a":[{"b":7}]}""")), At(1, "none"));
        var result = await Run(engine,
            """
            EXTRACT orderId FROM message USING REGEX "OrderId=(?<value>\d+)"
            EXTRACT b FROM payload USING JSONPATH "$.a[0].b"
            LET twice = number(orderId) * 2
            WHERE orderId IS NOT NULL SELECT orderId, twice, b, concat(orderId, "-", b) AS both
            """);
        Assert.Equal(["42", 84L, 7L, "42-7"], Assert.Single(result.Rows).Values);
    }

    [Fact]
    public async Task Virtual_fields_can_use_each_other_but_not_themselves()
    {
        _definitions.Use(Workspace.Create("w", T0) with
        {
            VirtualFields =
            [
                new VirtualField { Id = "1", Name = "order_id", Expression = """regex_extract(message, "order (\d+)")""" },
                new VirtualField { Id = "2", Name = "big_order", Expression = "number(order_id) > 100" },
                new VirtualField { Id = "3", Name = "loop", Expression = "loop + 1" },
            ],
        });
        var engine = Engine(At(0, "order 7"), At(1, "order 700"));
        Assert.Equal(["700"], (await Run(engine, "WHERE big_order SELECT orderId")).Column("orderId"));
        Assert.Contains("refers to itself", engine.Analyze("WHERE loop = 1", [TestData.Source("app")]).Diagnostics[0].Message);
    }

    [Fact]
    public async Task Correlation_summarizes_records_across_sources()
    {
        var engine = Engine(
            At(0, "a", "c1", service: "web"), At(2, "b", "c1", LogSeverity.Error, "pay"), At(100, "late", "c1", service: "web"), At(1, "a", "c2"), At(1, "no id"));
        var result = await Run(engine, "CORRELATE BY correlationId WHERE duration > 500ms");
        Assert.Equal(["c1"], result.Column("correlationId"));
        Assert.Equal([TimeSpan.FromSeconds(100)], result.Column("duration"));
        Assert.Equal(["pay, web"], result.Column("services"));
        Assert.Equal([1L], result.Column("error_count"));
        Assert.Contains(result.Report.Notes, n => n.StartsWith("1 record(s) have no value"));

        var split = await Run(engine, "CORRELATE BY correlationId WITHIN 30s ORDER BY start_time", null, "app", "other");
        Assert.Equal([4L, 2L, 2L], split.Column("count"));
        Assert.Equal(["app, other", "app, other", "app, other"], split.Column("sources"));
    }

    [Fact]
    public async Task Incomplete_sequences_are_found()
    {
        var engine = Engine(
            At(0, "OrderCreated", "a"), At(1, "PaymentStarted", "a"), At(2, "PaymentCompleted", "a"),
            At(0, "OrderCreated", "b"), At(1, "PaymentStarted", "b"), At(500, "unrelated"));
        var result = await Run(engine, "SEQUENCE BY correlationId WITHIN 30s \"OrderCreated\" THEN \"PaymentStarted\" THEN \"PaymentCompleted\" FIND INCOMPLETE");
        Assert.Equal(["b"], result.Column("correlationId"));
        Assert.Equal(["PaymentCompleted"], result.Column("missing"));
        Assert.Contains("not observed", (string)result.Column("issues")[0]!);
        Assert.Contains(result.Report.Notes, n => n.Contains("1 complete, 1 incomplete"));
    }

    [Fact]
    public async Task Limits_are_reported_and_never_silent()
    {
        var engine = Engine([.. Enumerable.Range(0, 50).Select(i => At(i, $"m{i}", $"c{i}"))]);
        Assert.Contains("40", Assert.Single((await Run(engine, "WHERE TRUE", new LdqlLimits { MaxRecords = 40 })).Report.IncompleteReasons));
        Assert.Contains("5 rows", Assert.Single((await Run(engine, "WHERE TRUE", new LdqlLimits { MaxRows = 5 })).Report.IncompleteReasons));
        Assert.Contains("10 groups", Assert.Single((await Run(engine, "GROUP BY message", new LdqlLimits { MaxGroups = 10 })).Report.IncompleteReasons));
        Assert.True((await Run(engine, "LIMIT 5")).Report.IsComplete);
    }

    [Fact]
    public async Task A_failing_source_makes_the_result_incomplete_but_keeps_its_rows()
    {
        _failAfter = 3;
        var result = await Run(Engine([.. Enumerable.Range(0, 10).Select(i => At(i, "m"))]), "GROUP BY message");
        Assert.Contains("disk on fire", Assert.Single(result.Report.IncompleteReasons));
    }

    [Fact]
    public async Task Values_that_cannot_be_compared_are_counted()
    {
        var result = await Run(Engine(At(0, "a", attributes: ("n", "abc")), At(1, "b", attributes: ("n", 5L))), "WHERE n > 1");
        Assert.Single(result.Rows);
        Assert.Contains(result.Report.Notes, n => n.StartsWith("1 comparison(s)"));
    }

    [Fact]
    public async Task Conditions_use_original_values_and_results_are_masked()
    {
        _masker.Configure(new MaskingOptions { IsEnabled = true });
        var result = await Run(Engine(At(0, "mail to ann@example.com"), At(1, "x")), "WHERE message CONTAINS \"ann@example.com\"");
        Assert.Equal(["mail to ***@***"], result.Column("message"));
        Assert.Equal("mail to ***@***", result.Rows[0].Entry!.Body);
    }

    [Fact]
    public async Task Cancellation_ends_the_query()
    {
        using var cts = new CancellationTokenSource();
        var engine = Engine([.. Enumerable.Range(0, 1000).Select(i => At(i, "m"))]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var e in engine.ExecuteAsync("WHERE TRUE", [TestData.Source("app")], new LdqlLimits(), cts.Token))
            {
                await cts.CancelAsync();
            }
        });
    }

    [Fact]
    public async Task Only_lossless_conditions_are_sent_to_a_source()
    {
        _capabilities = new LogSourceCapabilities
        {
            SupportsIdentifierSearch = true, SupportsFullTextSearch = true, SupportsTimeFiltering = true, SupportsSeverityFiltering = true,
        };
        const string Query = """LAST 1h WHERE level >= "Error" AND message CONTAINS "time" AND trace_id = "ab12cd34" AND service = "x" GROUP BY service WHERE count > 1""";
        await Run(Engine(), Query);
        var sent = _connector!.LastQuery!;
        Assert.Equal([LogSeverity.Error, LogSeverity.Critical], sent.Severities.Order());
        Assert.NotNull(sent.From);
        Assert.Equal("ab12cd34", sent.CorrelationValue);
        Assert.Null(sent.SearchText); // this source searches whole words and would miss "timeout"

        _capabilities = _capabilities with { SupportsSubstringSearch = true };
        await Run(Engine(), Query);
        Assert.Equal("time", _connector!.LastQuery!.SearchText);

        await Run(Engine(), """WHERE level = "Error" OR trace_id = "ab12cd34" """);
        Assert.Empty(_connector!.LastQuery!.Severities);
        Assert.Null(_connector.LastQuery.CorrelationValue);

        await Run(Engine(), """LET level = "x" WHERE level = "Error" """);
        Assert.Empty(_connector!.LastQuery!.Severities);
    }

    [Theory]
    [InlineData("FROM all_sources")]
    [InlineData("FROM all_sources SINCE \"2026-12-01T10:00:02Z\" WHERE level >= \"Error\"")]
    [InlineData("FROM all_sources LET n = length(message) GROUP BY service AGGREGATE max(n) AS longest ORDER BY count DESC")]
    [InlineData("FROM all_sources SEQUENCE BY correlation_id \"start\" THEN \"end\" FIND ANY")]
    [InlineData("FROM all_sources ORDER BY message LIMIT 3")]
    public async Task Records_in_memory_give_the_same_result_as_a_source(string query)
    {
        var entries = Enumerable.Range(0, 20).Select(i => At(i / 2.0, i % 2 == 0 ? "start" : "end" + i, "id" + (i / 3), i % 5 == 0 ? LogSeverity.Error : LogSeverity.Information, "s" + (i % 3))).ToArray();
        var engine = Engine(entries);
        var expected = await Run(engine, query);
        var actual = engine.Evaluate(query, entries, [TestData.Source("app")], new LdqlLimits(), CancellationToken.None);
        Assert.NotEmpty(actual.Rows);
        Assert.Equal(expected.Columns, actual.Columns);
        Assert.Equal(expected.Rows.Select(r => string.Join("|", r.Values)), actual.Rows.Select(r => string.Join("|", r.Values)));
        Assert.Equal(expected.Report.Notes, actual.Report.Notes);
        Assert.Throws<LdqlException>(() => engine.Evaluate("WHERE (", entries, [], new LdqlLimits(), CancellationToken.None));
    }
}
