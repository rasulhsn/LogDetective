using LogDetective.Application.Clocks;
using LogDetective.Application.Definitions;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Relationships;
using LogDetective.Application.Visualization;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;

namespace LogDetective.Application.Tests;

public class ClockAnalyzerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Dictionary<string, string> Names = new() { ["src"] = "app" };
    private readonly ClockAnalyzer _analyzer;

    public ClockAnalyzerTests()
    {
        var expressions = new RecordExpressions(new WorkspaceDefinitions(), TimeProvider.System);
        _analyzer = new ClockAnalyzer(new RelationshipEngine(expressions), expressions, new ClockAnalysisOptions());
    }

    private ClockAnalysis Analyze(IEnumerable<LogEntry> entries, ClockSettings? settings = null, RelationshipSettings? relationships = null, IReadOnlyList<CorrelationRule>? rules = null) =>
        _analyzer.Analyze(entries.ToList(), rules ?? CorrelationRule.Standard, relationships ?? new(), settings ?? new(), Names, CancellationToken.None);

    private static LogEntry At(double ms, string service, string? id = null, string body = "x", string? raw = null, string? record = null, params (string, object?)[] fields) =>
        TestData.Entry(body, timestamp: T0.AddMilliseconds(ms), correlationId: id, service: service, attributes: fields.ToDictionary(f => f.Item1, f => f.Item2))
            with { RawRecord = raw, OriginalRecordId = record };

    private static LogEntry Span(double startMs, double durationMs, string service, string trace, string span, string? parent, string? kind)
    {
        var start = ((T0 - DateTimeOffset.UnixEpoch).Ticks * 100) + (long)(startMs * 1_000_000);
        var fields = new Dictionary<string, object?> { ["start_time_unix_nano"] = start, ["end_time_unix_nano"] = start + (long)(durationMs * 1_000_000) };
        if (parent is not null) fields["parent_span_id"] = parent;
        if (kind is not null) fields["span.kind"] = kind;
        return TestData.Entry("span", timestamp: T0.AddMilliseconds(startMs), traceId: trace, spanId: span, service: service, attributes: fields);
    }

    /// <summary>Calls every second. The server takes 40 ms, the network a few milliseconds that vary.</summary>
    private static IEnumerable<LogEntry> Calls(int count, string client, string server, Func<int, double> offsetMs, bool kinds = true, double everyMs = 1000, string prefix = "")
    {
        var random = new Random(7);
        for (var i = 0; i < count; i++)
        {
            var there = 2 + (random.NextDouble() * 6);
            var back = 2 + (random.NextDouble() * 6);
            var trace = $"{prefix}{client}{server}{i:x8}";
            yield return Span(i * everyMs, there + 40 + back, client, trace, $"a{i:x}", null, kinds ? "client" : null);
            yield return Span((i * everyMs) + there + offsetMs(i), 40, server, trace, $"b{i:x}", $"a{i:x}", kinds ? "server" : null);
        }
    }

    private static ClockResult Of(ClockAnalysis analysis, string origin) => Assert.Single(analysis.Clocks, c => c.Origin == origin);

    [Fact]
    public void Equal_clocks_produce_no_offset()
    {
        var analysis = Analyze(Calls(100, "gateway", "orders", _ => 0));
        Assert.DoesNotContain(analysis.Findings, f => f.IsClockIssue);
        var orders = analysis.Clocks.Single(c => !c.IsReference);
        Assert.False(orders.IsOffsetCertain);
        Assert.True(orders.Lower < TimeSpan.Zero && orders.Upper > TimeSpan.Zero);
        Assert.Equal(ClockEvidence.Strong, orders.Evidence);
        Assert.Null(orders.SuggestedCorrection);
        Assert.Equal(0, analysis.AffectedTransactions);
    }

    [Theory]
    [InlineData(2400)]
    [InlineData(-850)]
    public void A_constant_offset_is_estimated_with_a_range_that_contains_it(double offset)
    {
        var analysis = Analyze(Calls(100, "gateway", "payment", _ => offset), new() { Reference = "gateway" });
        var payment = Of(analysis, "payment");
        Assert.Equal(offset, payment.Estimate!.Value.TotalMilliseconds, 5.0);
        Assert.InRange(offset, payment.Lower!.Value.TotalMilliseconds, payment.Upper!.Value.TotalMilliseconds);
        Assert.Equal((ClockEvidence.Strong, 100, 0, 100), (payment.Evidence, payment.Samples, payment.Rejected, payment.AffectedTransactions));
        Assert.Equal(-offset, payment.SuggestedCorrection!.Value.TotalMilliseconds, 5.0);
        var finding = Assert.Single(analysis.Findings, f => f.IsClockIssue);
        Assert.Equal((ClockIssueKind.Offset, "payment", "gateway"), (finding.Kind, finding.Origin, finding.Reference));
        Assert.Contains(offset > 0 ? "ahead of" : "behind", finding.Title);
        Assert.NotEmpty(finding.Records);
        Assert.NotEmpty(finding.Limitations);
        Assert.NotEmpty(finding.NextSteps);
        Assert.Contains("median", finding.Explanation);
    }

    [Fact]
    public void One_way_records_give_a_limit_but_never_a_value()
    {
        // The consumer is 5 s behind; every message needs 100 to 400 ms.
        var entries = Enumerable.Range(0, 40).SelectMany(i => new[]
        {
            At(i * 1000, "producer", fields: [("message_id", $"m{i}"), ("messaging.operation", "publish")]),
            At((i * 1000) + 100 + (i % 7 * 50) - 5000, "consumer", fields: [("message_id", $"m{i}"), ("messaging.operation", "receive")]),
        });
        var analysis = Analyze(entries, new() { Reference = "producer" });
        var consumer = Of(analysis, "consumer");
        Assert.Null(consumer.Estimate);
        Assert.Null(consumer.Lower);
        Assert.Equal(-4900, consumer.Upper!.Value.TotalMilliseconds, 15.0);
        Assert.True(consumer.IsOffsetCertain);
        Assert.Equal(ClockEvidence.Moderate, consumer.Evidence);
        Assert.Null(consumer.SuggestedCorrection);
        Assert.Contains("at least", Assert.Single(analysis.Findings, f => f.Kind == ClockIssueKind.Offset).Title);
        Assert.Equal(40, analysis.Contradictions[ClockContradiction.ConsumerBeforeProducer]);
    }

    [Fact]
    public void A_slow_queue_is_not_a_wrong_clock()
    {
        var entries = Enumerable.Range(0, 40).SelectMany(i => new[]
        {
            At(i * 1000, "producer", fields: [("message_id", $"m{i}"), ("messaging.operation", "publish")]),
            At((i * 1000) + 60_000, "consumer", fields: [("message_id", $"m{i}"), ("messaging.operation", "receive")]),
        });
        var analysis = Analyze(entries);
        Assert.DoesNotContain(analysis.Findings, f => f.IsClockIssue);
        Assert.All(analysis.Clocks, c => Assert.False(c.IsOffsetCertain));
    }

    [Fact]
    public void Requests_and_responses_in_plain_records_enclose_the_offset()
    {
        var entries = Enumerable.Range(0, 35).Select(i => (i, Start: i * 500.123)).SelectMany(c => new[]
        {
            At(c.Start, "web", $"r{c.i}", "Sending HTTP request GET http://api/orders"),
            At(c.Start + 5 + 700, "api", $"r{c.i}", "Request starting HTTP/1.1 GET http://api/orders"),
            At(c.Start + 45 + 700, "api", $"r{c.i}", "Request finished HTTP/1.1 GET http://api/orders - 200"),
            At(c.Start + 50, "web", $"r{c.i}", "Received HTTP response headers after 50ms - 200"),
        });
        var analysis = Analyze(entries, new() { Reference = "web" });
        var api = Of(analysis, "api");
        Assert.Equal(700, api.Estimate!.Value.TotalMilliseconds, 1.0);
        Assert.Equal(ClockEvidence.Strong, api.Evidence);
        Assert.Equal(35, analysis.Contradictions[ClockContradiction.ResponseBeforeRequest]);
    }

    [Fact]
    public void Broken_timestamps_are_rejected_as_outliers()
    {
        var entries = Calls(100, "gateway", "payment", i => i % 20 == 3 ? 90_000 : 1200);
        var payment = Of(Analyze(entries, new() { Reference = "gateway" }), "payment");
        Assert.Equal(5, payment.Rejected);
        Assert.Equal(1200, payment.Estimate!.Value.TotalMilliseconds, 5.0);
        Assert.Equal(ClockEvidence.Strong, payment.Evidence);
    }

    [Fact]
    public void Too_few_or_contradicting_samples_give_no_offset()
    {
        var few = Analyze(Calls(2, "gateway", "shipping", _ => 9000), new() { Reference = "gateway" });
        Assert.Null(few.Clocks.Single(c => c.Origin == "shipping").SuggestedCorrection);
        Assert.Contains(few.Findings, f => f is { Kind: ClockIssueKind.InsufficientEvidence, Evidence: ClockEvidence.Insufficient });
        Assert.DoesNotContain(few.Findings, f => f.IsClockIssue);

        var random = new Random(1);
        var wild = Analyze(Calls(60, "gateway", "shipping", _ => (random.NextDouble() - 0.5) * 20_000), new() { Reference = "gateway" });
        Assert.Null(wild.Clocks.Single(c => c.Origin == "shipping").SuggestedCorrection);
    }

    [Fact]
    public void A_drift_is_told_from_a_constant_offset()
    {
        // 200 ms per minute for ten minutes.
        var analysis = Analyze(Calls(120, "gateway", "payment", i => i * 5 / 60d * 200, everyMs: 5000), new() { Reference = "gateway" });
        var finding = Assert.Single(analysis.Findings, f => f.IsClockIssue);
        Assert.Equal(ClockIssueKind.Drift, finding.Kind);
        var pair = Assert.Single(analysis.Pairs);
        var drift = pair.From == "gateway" ? pair.DriftPerHour : -pair.DriftPerHour;
        Assert.Equal(12_000, drift.TotalMilliseconds, 200.0);
        Assert.Null(Of(analysis, "payment").SuggestedCorrection);
        Assert.Equal(120, pair.Points.Count);
    }

    [Fact]
    public void A_sudden_change_is_told_from_a_drift()
    {
        var analysis = Analyze(Calls(120, "gateway", "payment", i => i < 70 ? 0 : 3000, everyMs: 5000), new() { Reference = "gateway" });
        var pair = Assert.Single(analysis.Pairs);
        Assert.Equal(ClockModel.Step, pair.Model);
        Assert.Equal(T0.AddSeconds(350), pair.StepAt!.Value, TimeSpan.FromSeconds(6));
        Assert.Equal(3000, Math.Abs(pair.Step.TotalMilliseconds), 10.0);
        Assert.Contains(analysis.Findings, f => f.Kind == ClockIssueKind.SuddenChange);
    }

    [Theory]
    [InlineData(4 * 60)]
    [InlineData(-(5 * 60 + 30))]
    public void A_whole_number_of_quarter_hours_is_reported_as_a_time_zone(int minutes)
    {
        var analysis = Analyze(Calls(60, "gateway", "legacy", _ => minutes * 60_000d), new() { Reference = "gateway" });
        Assert.Equal(ClockIssueKind.TimeZone, Assert.Single(analysis.Findings, f => f.IsClockIssue).Kind);
        Assert.Equal(TimeSpan.FromMinutes(-minutes), Of(analysis, "legacy").SuggestedCorrection);
    }

    [Fact]
    public void Nested_spans_without_a_kind_are_only_moderate_evidence()
    {
        var payment = Of(Analyze(Calls(100, "gateway", "payment", _ => 2000, kinds: false), new() { Reference = "gateway" }), "payment");
        Assert.Equal(ClockEvidence.Moderate, payment.Evidence);
        Assert.NotNull(payment.SuggestedCorrection);
    }

    [Theory]
    [InlineData("api", "worker")]
    [InlineData("worker", "api")]
    public void Inner_spans_that_outlive_their_caller_are_not_a_wrong_clock(string caller, string inner)
    {
        var random = new Random(3);
        var entries = Enumerable.Range(0, 60).SelectMany(i => new[]
        {
            Span(i * 1000.5, 300 + (random.NextDouble() * 300), caller, $"t{i:x4}", $"a{i:x}", null, null),
            Span((i * 1000.5) + 290, 50 + (random.NextDouble() * 200), inner, $"t{i:x4}", $"b{i:x}", $"a{i:x}", null),
        });
        var analysis = Analyze(entries);
        Assert.DoesNotContain(analysis.Findings, f => f.IsClockIssue);
        Assert.All(analysis.Clocks, c => Assert.Null(c.SuggestedCorrection));
    }

    [Fact]
    public void Clocks_are_compared_over_others_and_separate_groups_are_reported()
    {
        LogEntry[] entries =
        [
            .. Calls(50, "gateway", "orders", _ => 0), .. Calls(50, "orders", "billing", _ => 1500, prefix: "x"), .. Calls(40, "batch", "archive", _ => 0),
            At(0, "lonely"),
        ];
        var analysis = Analyze(entries, new() { Reference = "gateway" });
        var billing = Of(analysis, "billing");
        Assert.Equal(["orders", "billing"], billing.Path.Select(p => p.To));
        Assert.Equal(1500, billing.Estimate!.Value.TotalMilliseconds, 10.0);
        Assert.Contains("orders", Assert.Single(analysis.Findings, f => f.Kind == ClockIssueKind.Offset).Explanation);
        Assert.Equal(3, analysis.Clocks.Select(c => c.Group).Distinct().Count());
        Assert.Equal(2, analysis.Findings.Count(f => f.Kind == ClockIssueKind.NotComparable));
    }

    [Fact]
    public void The_automatic_reference_is_the_clock_that_agrees_with_most_others()
    {
        LogEntry[] entries = [.. Calls(40, "a-wrong", "b", _ => -3000), .. Calls(40, "a-wrong", "c", _ => -3000), .. Calls(40, "a-wrong", "d", _ => -3000)];
        var analysis = Analyze(entries);
        Assert.All(analysis.Clocks, c => Assert.NotEqual("a-wrong", c.Reference));
        Assert.Equal(3000, Of(analysis, "a-wrong").Estimate!.Value.TotalMilliseconds, 10.0);
    }

    [Fact]
    public void Similar_times_without_a_relationship_say_nothing()
    {
        var analysis = Analyze(Enumerable.Range(0, 100).SelectMany(i => new[] { At(i * 10, "a"), At((i * 10) - 5000, "b") }));
        Assert.Empty(analysis.Pairs);
        Assert.All(analysis.Clocks, c => Assert.Null(c.Estimate));
    }

    [Fact]
    public void Disorder_inside_a_file_is_told_from_a_clock_that_was_set_back()
    {
        var late = Analyze(Enumerable.Range(0, 60).Select(i => At(i == 30 ? 29_000 - 1500 : i * 1000, "app", record: $"a.log:{i + 1}")));
        var disorder = Assert.Single(late.Findings);
        Assert.Equal((ClockIssueKind.OutOfOrder, 1), (disorder.Kind, disorder.Samples));

        var set = Analyze(Enumerable.Range(0, 60).Select(i => At(i < 30 ? i * 1000 : (i * 1000) - 60_000, "app", record: $"a.log:{i + 1}")));
        var jump = Assert.Single(set.Findings);
        Assert.Equal(ClockIssueKind.SuddenChange, jump.Kind);
        Assert.Contains("59 s", jump.Title);
    }

    [Fact]
    public void Missing_zones_coarse_precision_and_unread_times_are_reported_as_facts()
    {
        var entries = Enumerable.Range(0, 40).SelectMany(i => new[]
        {
            At(i * 1000, "coarse", raw: $"2026-12-01 10:00:{i:00} INFO x"),
            At((i * 1000) + 123, "fine", raw: $"2026-12-01T10:00:{i:00}.123Z INFO x"),
            TestData.Entry("x", service: "unread") with { RawRecord = $"level=info at 2026-12-01 10:00:{i:00} x" },
        });
        var findings = Analyze(entries).Findings.Where(f => f.Kind != ClockIssueKind.NotComparable).ToList();
        Assert.Equal([ClockIssueKind.MissingTimeZone, ClockIssueKind.Precision, ClockIssueKind.UnreadableTimestamps], findings.Select(f => f.Kind).Order());
        Assert.Equal(["coarse", "coarse", "unread"], findings.OrderBy(f => f.Kind).Select(f => f.Origin));
    }

    [Fact]
    public void Late_arrival_and_negative_durations_are_not_offsets()
    {
        LogEntry[] entries =
        [
            At(0, "shipper", fields: ("event.ingested", T0.AddMinutes(20).ToString("O"))),
            At(0, "worker", fields: [("start_time_unix_nano", 1_790_000_000_000_000_000L), ("end_time_unix_nano", 1_789_999_999_000_000_000L)]),
        ];
        var findings = Analyze(entries).Findings;
        Assert.Contains(findings, f => f is { Kind: ClockIssueKind.DelayedIngestion, Origin: "shipper" });
        Assert.Contains(findings, f => f is { Kind: ClockIssueKind.NegativeDuration, Origin: "worker" });
        Assert.DoesNotContain(findings, f => f.IsClockIssue);
    }

    [Fact]
    public void Clocks_can_be_grouped_by_host()
    {
        var entries = Calls(40, "web", "api", _ => 0).Select((e, i) => e with { HostName = e.ServiceName == "web" ? "node-1" : i % 4 < 2 ? "node-2" : "node-3" });
        Assert.Equal(["node-1", "node-2", "node-3"], Analyze(entries, new() { Grouping = ClockGrouping.Host }).Clocks.Select(c => c.Origin).Order());
    }

    [Fact]
    public void Corrections_in_use_do_not_change_the_analysis()
    {
        var entries = Calls(50, "gateway", "payment", _ => 2400).ToList();
        var settings = new ClockSettings { Reference = "gateway" };
        var before = Of(Analyze(entries, settings), "payment");
        var after = Of(Analyze(entries, settings, new() { ClockCorrections = [new("payment", before.SuggestedCorrection!.Value)] }), "payment");
        Assert.Equal((before.Estimate, before.SuggestedCorrection), (after.Estimate, after.SuggestedCorrection));
    }

    [Fact]
    public void The_result_does_not_depend_on_the_order_of_the_records()
    {
        var entries = Calls(80, "gateway", "payment", i => 500 + (i % 3)).Concat(Calls(30, "payment", "bank", _ => -200)).ToArray();
        string Describe() => string.Join("\n", Analyze(entries).Clocks.Select(c => $"{c.Origin}|{c.Estimate}|{c.Lower}|{c.Upper}|{c.Evidence}|{c.Reference}"));
        var expected = Describe();
        new Random(5).Shuffle(entries);
        Assert.Equal(expected, Describe());
    }

    [Fact]
    public void An_event_rule_that_cannot_be_read_is_reported_and_analysis_stops_on_request()
    {
        Assert.Contains(Analyze(Calls(5, "a", "b", _ => 0), new() { EventRules = [new(ClockEventPhase.RequestSent, "message STARTS")] }).Notes, n => n.Contains("message STARTS"));
        Assert.Throws<OperationCanceledException>(() => _analyzer.Analyze(Calls(5, "a", "b", _ => 0).ToList(), CorrelationRule.Standard, new(), new(), Names, new CancellationToken(true)));
    }

    [Theory]
    [InlineData("2026-12-01T10:00:00.123Z x", true)]
    [InlineData("""{"timestamp":"2026-12-01T10:00:00.1230000\u002B00:00"}""", true)]
    [InlineData("2026-12-01 10:00:00,123 +0400 x", true)]
    [InlineData("""1.2.3.4 - - [01/Dec/2026:10:00:00 +0000] "GET /" 200""", true)]
    [InlineData("2026-12-01 10:00:00 INFO x", false)]
    [InlineData("2026-12-01 10:00:00 -42 items", false)]
    [InlineData("""{"ts":1796119200123}""", null)]
    public void The_original_text_tells_whether_a_zone_was_stated(string raw, bool? expected) =>
        Assert.Equal(expected, TimestampText.Find(TestData.Entry() with { RawRecord = raw })!.Value.HasZone);

    [Theory]
    [InlineData("a,b", "b", "a>b")]
    [InlineData("a,b", "b,c", "a>b b>c")]
    [InlineData("a,b", "c,d", "")]
    [InlineData("a,b,c", "b,c,d", "")]
    public void Callers_and_callees_are_paired_only_when_one_arrangement_is_possible(string senders, string receivers, string expected) =>
        Assert.Equal(expected, string.Join(" ", ClockSampleCollector.Arrange(senders.Split(','), receivers.Split(',')).Select(p => $"{p.Client}>{p.Server}")));

    // ---- The corrected timeline --------------------------------------------------------------------------------

    [Fact]
    public void A_correction_is_applied_once_and_can_be_switched_off()
    {
        var entry = At(0, "payment");
        var settings = new RelationshipSettings { ClockCorrections = [new("PAYMENT", TimeSpan.FromSeconds(-2)), new("app", TimeSpan.FromSeconds(5))] };
        var clock = RecordClock.Create(settings, Names);
        Assert.Equal(T0.AddSeconds(-2), clock.TimeOf(entry));
        Assert.Equal(T0.AddSeconds(-2), clock.TimeOf(entry));
        Assert.Equal(T0.AddSeconds(5), clock.TimeOf(entry with { ServiceName = null }));
        Assert.Equal(T0, entry.Timestamp);
        Assert.False(RecordClock.Create(settings with { UseClockCorrections = false }, Names).IsCorrecting);
        Assert.Null(clock.TimeOf(TestData.Entry("undated", service: "payment")));
    }

    [Fact]
    public void Timeline_replay_and_transactions_use_the_same_corrected_time()
    {
        LogEntry[] entries = [At(0, "web", "r"), At(5000, "payment", "r"), At(2000, "web", "r")];
        var settings = new RelationshipSettings { ClockCorrections = [new("payment", TimeSpan.FromSeconds(-4))] };
        var clock = RecordClock.Create(settings, Names);
        Assert.Equal(T0.AddSeconds(2), EventTimelineBuilder.Build(entries, TimelineLane.All[0], 10, 10, clock: clock).End, TimeSpan.FromSeconds(0.5));
        var replay = new ReplaySession(entries, clock);
        Assert.Equal(["web", "payment", "web"], replay.Recent(0).Concat(Play(replay)).Select(e => e.ServiceName));
        var engine = new RelationshipEngine(new RecordExpressions(new WorkspaceDefinitions(), TimeProvider.System));
        var transaction = Assert.Single(engine.Analyze(entries, CorrelationRule.Standard, settings, Names, CancellationToken.None).Transactions);
        Assert.Equal(TimeSpan.FromSeconds(2), transaction.ObservedDuration);

        static IEnumerable<LogEntry> Play(ReplaySession session)
        {
            for (var entry = session.Current; entry is not null; entry = session.Next())
            {
                yield return entry;
            }
        }
    }

    [Fact]
    public void Ldql_keeps_timestamp_and_offers_the_corrected_time_as_a_field_of_its_own()
    {
        var definitions = new WorkspaceDefinitions();
        definitions.Use(Domain.Workspaces.Workspace.Create("w", T0) with { Relationships = new() { ClockCorrections = [new("payment", TimeSpan.FromSeconds(-4))] } });
        var expressions = new RecordExpressions(definitions, TimeProvider.System);
        var entry = At(0, "payment");
        Assert.Equal(T0, expressions.Compile("timestamp", Names)(entry));
        Assert.Equal(T0.AddSeconds(-4), expressions.Compile("corrected_timestamp", Names)(entry));
        Assert.Equal(T0, expressions.Compile("corrected_timestamp", Names)(At(0, "web")));
    }
}
