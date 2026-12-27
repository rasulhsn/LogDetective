using LogDetective.Application.Definitions;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Relationships;
using LogDetective.Application.Tracing;
using LogDetective.Application.Visualization;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;

namespace LogDetective.Application.Tests;

public class VisualizationTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>A span whose start and end are both in the record.</summary>
    private static LogEntry Span(string id, string? parent, string service, double start, double end, LogSeverity level = LogSeverity.Information, string? name = null, string trace = "t1") =>
        Record(end, service, id, parent, level, name ?? id, trace,
            ("start_time_unix_nano", Nano(start)), ("end_time_unix_nano", Nano(end)));

    private static LogEntry Record(double at, string? service, string? span = null, string? parent = null, LogSeverity level = LogSeverity.Information, string body = "x", string trace = "t1", params (string, object?)[] fields) =>
        TestData.Entry(body, level, T0.AddMilliseconds(at), traceId: trace, spanId: span, service: service,
            attributes: fields.Append(("parent_span_id", parent)).Where(f => f.Item2 is not null).ToDictionary(f => f.Item1, f => f.Item2));

    private static long Nano(double ms) => ((T0.AddMilliseconds(ms) - DateTimeOffset.UnixEpoch).Ticks) * 100;

    private static IReadOnlyList<Transaction> Transactions(params LogEntry[] entries) =>
        new RelationshipEngine(new RecordExpressions(new WorkspaceDefinitions(), TimeProvider.System))
            .Analyze(entries, CorrelationRule.Standard, new(), new Dictionary<string, string>(), CancellationToken.None).Transactions;

    private static TraceView Trace(params LogEntry[] entries) => TraceBuilder.Build(Assert.Single(Transactions(entries)));

    [Fact]
    public void Spans_form_a_tree_with_self_time_and_critical_path()
    {
        var trace = Trace(
            Span("root", null, "web", 0, 100), Span("fast", "root", "cache", 5, 15), Span("slow", "root", "orders", 20, 95),
            Span("db", "slow", "db", 30, 90), Span("audit", "slow", "audit", 30, 40));
        Assert.Equal(["root", "fast", "slow", "db", "audit"], trace.Rows.Select(r => r.Id).OrderBy(i => i == "audit" ? 4 : i == "db" ? 3 : i == "slow" ? 2 : i == "fast" ? 1 : 0));
        var byId = trace.Rows.ToDictionary(r => r.Id);
        Assert.Equal((0, 1, 1, 2), (byId["root"].Depth, byId["fast"].Depth, byId["slow"].Depth, byId["db"].Depth));
        Assert.Equal(TimeSpan.FromMilliseconds(15), byId["root"].SelfTime);
        Assert.Equal(TimeSpan.FromMilliseconds(15), byId["slow"].SelfTime);
        Assert.True(byId["db"].IsCritical);
        Assert.False(byId["audit"].IsCritical);
        Assert.True(byId["db"].IsBottleneck);
        Assert.All(trace.Rows, r => Assert.Equal(TimingSource.Measured, r.Timing));
        Assert.Empty(trace.Warnings);
    }

    [Fact]
    public void Durations_that_are_not_in_the_logs_are_marked_as_observed()
    {
        var trace = Trace(Record(0, "web", "a"), Record(50, "web", "a"), Record(80, "db", "b", "a", fields: ("duration_ms", 20L)), Record(90, "mail"));
        var (a, b, mail) = (trace.Rows.Single(r => r.Id == "a"), trace.Rows.Single(r => r.Id == "b"), trace.Rows.Single(r => r.IsGroup));
        Assert.Equal((TimingSource.Observed, TimeSpan.FromMilliseconds(50)), (a.Timing, a.Duration));
        Assert.Null(a.SelfTime);
        Assert.Equal((TimingSource.Reported, T0.AddMilliseconds(60)), (b.Timing, b.Start));
        Assert.False(mail.IsDurationKnown);
        Assert.Contains(trace.Warnings, w => w.Contains("no duration in the logs"));
        Assert.DoesNotContain(trace.Rows, r => r.IsBottleneck);
    }

    [Fact]
    public void Missing_parents_and_circles_do_not_hide_spans()
    {
        var trace = Trace(Span("a", "gone", "web", 0, 10), Span("b", "c", "x", 0, 10), Span("c", "b", "y", 0, 10));
        Assert.Equal(3, trace.Rows.Count);
        Assert.True(trace.Rows.Single(r => r.Id == "a").IsParentMissing);
        Assert.Contains(trace.Warnings, w => w.Contains("parent that is not in the loaded records"));
    }

    [Fact]
    public void Diagram_distinguishes_waiting_parallel_repeated_and_failed_calls()
    {
        var transaction = Assert.Single(Transactions(
            Span("root", null, "web", 0, 100), Span("p1", "root", "pay", 10, 20, LogSeverity.Error, "charge card"), Span("p2", "root", "pay", 30, 40, name: "charge card"),
            Span("s1", "root", "stock", 35, 60, name: "reserve"), Span("late", "root", "mail", 90, 150, name: "send")));
        var diagram = SequenceDiagramBuilder.Build(transaction, TraceBuilder.Build(transaction));
        DiagramMessage Call(string text, int nth = 0) => diagram.Messages.Where(m => m.Text == text && m.Kind != DiagramMessageKind.Return).ElementAt(nth);
        Assert.Equal("web", diagram.Participants[0]);
        Assert.Equal((DiagramMessageKind.Synchronous, 1, true), (Call("charge card").Kind, Call("charge card").Attempt, Call("charge card").HasError));
        Assert.Equal(2, Call("charge card", 1).Attempt);
        Assert.NotNull(Call("reserve").ParallelGroup);
        Assert.Equal(Call("charge card", 1).ParallelGroup, Call("reserve").ParallelGroup);
        Assert.Equal(DiagramMessageKind.Asynchronous, Call("send").Kind);
        Assert.All(diagram.Messages, m => Assert.Equal(RelationshipKind.Confirmed, m.Certainty));
        Assert.Contains(diagram.Notes, n => n.Contains("interpretation"));
    }

    [Fact]
    public void Handovers_without_spans_are_only_inferred()
    {
        var transaction = Assert.Single(Transactions(Record(0, "web"), Record(5, "orders"), Record(9, "orders")));
        var diagram = SequenceDiagramBuilder.Build(transaction, TraceBuilder.Build(transaction));
        var handover = Assert.Single(diagram.Messages, m => m.From != m.To);
        Assert.Equal((RelationshipKind.Inferred, DiagramMessageKind.Call), (handover.Certainty, handover.Kind));
        Assert.Contains(diagram.Notes, n => n.Contains("inferred"));

        Assert.Empty(ServiceMapBuilder.Build([transaction], new Dictionary<string, string>(), false, default).Edges);
        Assert.Equal(RelationshipKind.Inferred, Assert.Single(ServiceMapBuilder.Build([transaction], new Dictionary<string, string>(), true, default).Edges).Kind);
    }

    [Fact]
    public void Service_map_counts_calls_errors_and_latency_and_collapses_groups()
    {
        var transactions = Transactions(
            Span("r", null, "web", 0, 100), Span("a", "r", "orders", 10, 30), Span("b", "a", "db", 12, 20, LogSeverity.Error),
            Span("r2", null, "web", 0, 100, trace: "t2"), Span("a2", "r2", "orders", 10, 60, trace: "t2"));
        var map = ServiceMapBuilder.Build(transactions, new Dictionary<string, string>(), true, default);
        Assert.Equal(["db", "orders", "web"], map.Nodes.Select(n => n.Name).Order());
        var edge = map.Edges.Single(e => map.Nodes[e.To].Name == "orders");
        Assert.Equal((2L, 0L, TimeSpan.FromMilliseconds(50)), (edge.Calls, edge.Errors, edge.Latency));
        Assert.Equal(1, map.Edges.Single(e => map.Nodes[e.To].Name == "db").Errors);
        Assert.Equal(3, map.PathsThrough(map.Nodes.ToList().FindIndex(n => n.Name == "orders")).Count);

        var grouped = ServiceMapBuilder.Build(transactions, new Dictionary<string, string> { ["orders"] = "backend", ["db"] = "backend" }, true, default);
        Assert.Equal(2, grouped.Nodes.Count);
        Assert.Equal(["db", "orders"], grouped.Nodes.Single(n => n.Name == "backend").Members);
        Assert.Single(grouped.Edges);
    }

    [Theory]
    [InlineData("layered")]
    [InlineData("force")]
    [InlineData("circle")]
    public void Layouts_are_finite_deterministic_and_separate_nodes_even_with_circles(string id)
    {
        var nodes = Enumerable.Range(0, 8).Select(i => new ServiceNode("s" + i, 1, 0, [])).ToList();
        var edges = Enumerable.Range(0, 8).Select(i => new ServiceEdge(i, (i + 1) % 8, RelationshipKind.Confirmed, 1, 0)).ToList();
        var map = new ServiceMap(nodes, edges);
        var points = GraphLayout.Find(id).Arrange(map);
        Assert.Equal(points, GraphLayout.Find(id).Arrange(map));
        Assert.Equal(8, points.Select(p => (Math.Round(p.X, 3), Math.Round(p.Y, 3))).Distinct().Count());
        Assert.All(points, p => Assert.True(Math.Abs(p.X) <= 0.501 && Math.Abs(p.Y) <= 0.501 && Math.Abs(p.Z) <= 0.501));
        Assert.Empty(GraphLayout.Find(id).Arrange(ServiceMap.Empty));
        Assert.Single(GraphLayout.Find(id).Arrange(new ServiceMap(nodes[..1], [])));
    }

    [Fact]
    public void Layered_layout_puts_callers_left()
    {
        var map = new ServiceMap([new("db", 1, 0, []), new("web", 1, 0, []), new("orders", 1, 0, [])], [new(1, 2, RelationshipKind.Confirmed, 1, 0), new(2, 0, RelationshipKind.Confirmed, 1, 0), new(1, 0, RelationshipKind.Confirmed, 1, 0)]);
        var p = GraphLayout.Find("layered").Arrange(map);
        Assert.True(p[1].X < p[2].X && p[2].X < p[0].X);
    }

    [Fact]
    public void Timeline_counts_every_dated_record_once_and_reports_the_rest()
    {
        var entries = Enumerable.Range(0, 1000).Select(i => Record(i, "s" + (i % 5), level: i % 10 == 0 ? LogSeverity.Error : LogSeverity.Information, fields: ("duration_ms", 4L)))
            .Append(TestData.Entry("no time", timestamp: null) with { Timestamp = null }).ToList();
        var timeline = EventTimelineBuilder.Build(entries, TimelineLane.Find("service"), 50, 3);
        Assert.Equal((3, 2, 1), (timeline.Lanes.Count, timeline.HiddenLanes, timeline.WithoutTimestamp));
        Assert.InRange(timeline.Intervals, 45, 51);
        Assert.Equal(600, timeline.Totals.Sum(c => c.Count));
        Assert.Equal(4, TimelineMetric.Find("duration").Read(timeline.Cells[0][0]), 6);
        Assert.Equal(1000, EventTimelineBuilder.Build(entries, TimelineLane.Find("service"), 50, 10).Totals.Sum(c => c.Count));
        Assert.Equal(1, EventTimelineBuilder.Build([entries[0]], TimelineLane.Find("service"), 50, 10).Intervals);
    }

    [Fact]
    public void Replay_moves_only_through_recorded_events()
    {
        var replay = new ReplaySession([Record(100, "b", level: LogSeverity.Error), Record(0, "a"), Record(5000, "a"), TestData.Entry("no time") with { Timestamp = null }]);
        Assert.Equal((3, 1, 1), (replay.Count, replay.WithoutTimestamp, replay.Played));
        Assert.Empty(replay.Advance(TimeSpan.FromMilliseconds(50)));
        Assert.Equal("b", Assert.Single(replay.Advance(TimeSpan.FromMilliseconds(50))).ServiceName);
        Assert.Equal(1, replay.ActivityWithin(TimeSpan.FromSeconds(1)).Single(s => s.Service == "b").Errors);
        Assert.Equal(T0.AddSeconds(5), replay.Next()!.Timestamp);
        Assert.True(replay.IsAtEnd);
        Assert.Null(replay.Next());
        var quiet = replay.ActivityWithin(TimeSpan.FromSeconds(1)).Single(s => s.Service == "b");
        Assert.Equal((0, T0.AddMilliseconds(100)), (quiet.Records, quiet.LastSeen));
        Assert.Equal("b", replay.Previous(TraceBuilderErrors)!.ServiceName);
        replay.Seek(T0.AddDays(-1));
        Assert.Equal(replay.Start, replay.Position);
        Assert.Null(new ReplaySession([]).Current);

        static bool TraceBuilderErrors(LogEntry e) => e.Severity == LogSeverity.Error;
    }

    [Fact]
    public void Incidents_are_intervals_with_unusually_many_errors()
    {
        var calm = Enumerable.Range(0, 600).Select(i => Record(i * 1000, "a"));
        var burst = Enumerable.Range(0, 20).Select(i => Record(300_000 + i, "a", level: LogSeverity.Error));
        var markers = new ReplaySession(calm.Concat(burst)).FindIncidents();
        Assert.Equal(2, markers.Count);
        Assert.Equal(20, markers[1].Errors);
        Assert.Empty(new ReplaySession(calm).FindIncidents());
    }
}
