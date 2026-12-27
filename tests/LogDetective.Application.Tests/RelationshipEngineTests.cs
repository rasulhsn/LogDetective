using LogDetective.Application.Definitions;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Relationships;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;

namespace LogDetective.Application.Tests;

public class RelationshipEngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Dictionary<string, string> Names = new() { ["src"] = "app" };
    private readonly RelationshipEngine _engine = new(new RecordExpressions(new WorkspaceDefinitions(), TimeProvider.System));

    private RelationshipResult Analyze(LogEntry[] entries, IReadOnlyList<CorrelationRule>? rules = null, RelationshipSettings? settings = null) =>
        _engine.Analyze(entries, rules ?? CorrelationRule.Standard, settings ?? new(), Names, CancellationToken.None);

    private static LogEntry At(double seconds, string? id = null, string? trace = null, string? span = null, string? parent = null, string? service = null, string body = "x",
        LogSeverity level = LogSeverity.Information, params (string, object?)[] fields) =>
        TestData.Entry(body, level, T0.AddSeconds(seconds), correlationId: id, traceId: trace, spanId: span, service: service,
            attributes: fields.Append(("parent_span_id", parent)).Where(f => f.Item2 is not null).ToDictionary(f => f.Item1, f => f.Item2));

    private static CorrelationRule Rule(string name, bool unique, double weight, TimeSpan? window, params CorrelationKeyPart[] parts) =>
        new() { Id = name, Name = name, IsUniqueIdentifier = unique, Weight = weight, Window = window, Parts = parts };

    [Fact]
    public void Different_identifiers_of_one_operation_are_joined_across_records()
    {
        // The middle record has both identifiers and connects the other two.
        var result = Analyze([At(0, id: "A", service: "web"), At(1, id: "A", trace: "AB01", service: "orders"), At(2, trace: "ab01", service: "db", level: LogSeverity.Error), At(3, id: "B")]);
        Assert.Equal(2, result.Transactions.Count);
        var first = result.Transactions[0];
        Assert.Equal(3, first.Confirmed.Count);
        Assert.Equal(["web", "orders", "db"], first.Services);
        Assert.Equal(TimeSpan.FromSeconds(2), first.ObservedDuration);
        Assert.Equal(1, first.ErrorCount);
        Assert.Equal(["Correlation ID: a", "Trace ID: ab01"], first.Identifiers);
    }

    [Fact]
    public void Fields_with_different_names_are_mapped()
    {
        var rule = Rule("Order", true, 1, null, new CorrelationKeyPart([new("order_id", "web"), new("regex_extract(message, \"order (\\w+)\")", "shipping"), new("ref.order")]));
        var result = Analyze([
            At(0, service: "web", fields: ("order_id", "77")), At(1, service: "shipping", body: "packed order 77 now"),
            At(2, service: "bank", fields: ("ref.order", 77L)), At(3, service: "bank", body: "order 77 is ignored: the extraction is for shipping"),
        ], [rule]);
        Assert.Equal(3, Assert.Single(result.Transactions).Confirmed.Count);
        Assert.Equal(1, result.Unrelated);
    }

    [Fact]
    public void Shared_values_are_inferred_and_never_merge_transactions()
    {
        var customer = Rule("Customer", false, 0.8, null, new CorrelationKeyPart([new("customer")]));
        var result = Analyze([At(0, id: "A", fields: ("customer", "c1")), At(1, id: "B", fields: ("customer", "c1")), At(2, fields: ("customer", "c1"))], [.. CorrelationRule.Standard, customer]);
        Assert.Equal(2, result.Transactions.Count);
        var a = result.Transactions[0];
        Assert.Single(a.Confirmed);
        Assert.Equal(2, a.Inferred.Count);
        Assert.All(a.Inferred, m => Assert.Equal((RelationshipKind.Inferred, 0.4, 1), (m.Kind, m.Score, m.Hops)));
        Assert.Contains("Customer: c1", a.Inferred[0].Reason);
    }

    [Fact]
    public void Inferred_relationships_are_followed_over_several_hops_with_a_falling_score()
    {
        var x = Rule("X", false, 0.8, null, new CorrelationKeyPart([new("x")]));
        var y = Rule("Y", false, 0.9, null, new CorrelationKeyPart([new("y")]));
        LogEntry[] entries = [At(0, id: "A", fields: ("x", "1")), At(1, id: "B", fields: [("x", "1"), ("y", "2")]), At(2, id: "C", fields: ("y", "2"))];
        var member = Analyze(entries, [.. CorrelationRule.Standard, x, y]).Transactions[0].Inferred[^1];
        Assert.Equal(2, member.Hops);
        Assert.Equal(0.72, member.Score, 6);
        Assert.Single(Analyze(entries, [.. CorrelationRule.Standard, x, y], new() { MaxHops = 1 }).Transactions[0].Inferred);
        Assert.Single(Analyze(entries, [.. CorrelationRule.Standard, x, y], new() { MinimumScore = 0.75 }).Transactions[0].Inferred);
    }

    [Fact]
    public void Values_that_many_operations_share_relate_nothing()
    {
        var rule = Rule("Region", false, 1, null, new CorrelationKeyPart([new("region")]));
        var result = Analyze([.. Enumerable.Range(0, 30).Select(i => At(i, id: $"id{i}", fields: ("region", "eu")))], [.. CorrelationRule.Standard, rule]);
        Assert.All(result.Transactions, t => Assert.Empty(t.Inferred));
        Assert.Contains(result.Notes, n => n.Contains("shared by more than 20"));
    }

    [Fact]
    public void A_window_separates_reused_identifiers()
    {
        var rule = Rule("Job", true, 1, TimeSpan.FromSeconds(10), new CorrelationKeyPart([new("job")]));
        var result = Analyze([At(0, fields: ("job", "nightly")), At(5, fields: ("job", "nightly")), At(100, fields: ("job", "nightly"))], [rule]);
        Assert.Equal([2, 1], result.Transactions.Select(t => t.Confirmed.Count));
    }

    [Fact]
    public void Every_part_of_a_composite_rule_must_match()
    {
        var rule = Rule("Tenant order", true, 1, null, new CorrelationKeyPart([new("tenant")]), new CorrelationKeyPart([new("order")]));
        var result = Analyze([At(0, fields: [("tenant", "a"), ("order", "1")]), At(1, fields: [("tenant", "b"), ("order", "1")]), At(2, fields: [("tenant", "a"), ("order", "1")]), At(3, fields: ("order", "1"))], [rule]);
        Assert.Equal([2, 1], result.Transactions.Select(t => t.Confirmed.Count));
        Assert.Equal(1, result.Unrelated);
    }

    [Fact]
    public void Parent_spans_are_linked_and_missing_ones_are_reported()
    {
        var result = Analyze([At(0, trace: "t1", span: "a1"), At(1, trace: "t1", span: "b1", parent: "a1"), At(2, trace: "t1", span: "c1", parent: "ff")]);
        var transaction = Assert.Single(result.Transactions);
        var link = Assert.Single(transaction.Links);
        Assert.Equal(("a1", "b1"), (link.From.SpanId, link.To.SpanId));
        var issue = Assert.Single(transaction.Issues);
        Assert.Equal(TransactionIssueKind.MissingParent, issue.Kind);
        Assert.Contains("'ff'", issue.Message);
    }

    [Fact]
    public void Circular_references_are_reported_once_and_do_not_hang()
    {
        var result = Analyze([At(0, trace: "t1", span: "a", parent: "c"), At(1, trace: "t1", span: "b", parent: "a"), At(2, trace: "t1", span: "c", parent: "b"), At(3, trace: "t1", span: "d", parent: "d")]);
        var cycles = Assert.Single(result.Transactions).Issues.Where(i => i.Kind == TransactionIssueKind.Cycle).ToList();
        Assert.Equal(2, cycles.Count);
        Assert.Contains(cycles, c => c.Message.Contains("d → d"));
    }

    [Fact]
    public void Clock_differences_are_reported_and_corrected_only_on_request()
    {
        LogEntry Span(double start, string service, string span, string? parent) => At(start + 1, trace: "t", span: span, parent: parent, service: service, fields: ("duration_ms", 1000L));
        LogEntry[] entries = [Span(10, "web", "a", null), Span(9.5, "db", "b", "a")];
        var clock = Assert.Single(Analyze(entries).Clocks);
        Assert.Equal(("web", "db", TimeSpan.FromMilliseconds(500)), (clock.CauseOrigin, clock.EffectOrigin, clock.LargestDifference));

        var corrected = Analyze(entries, settings: new() { ClockCorrections = [new("DB", TimeSpan.FromMilliseconds(600))] });
        Assert.Empty(corrected.Clocks);
        Assert.Equal(T0.AddMilliseconds(11_100), corrected.Transactions[0].Confirmed[^1].Time!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Equal(T0.AddSeconds(10.5), corrected.Transactions[0].Confirmed[^1].Entry.Timestamp);
    }

    [Fact]
    public void Records_without_a_timestamp_stay_members_but_have_no_position()
    {
        var undated = TestData.Entry("late", correlationId: "A");
        var transaction = Assert.Single(Analyze([undated, At(0, id: "A")]).Transactions);
        Assert.Null(transaction.Confirmed[^1].Time);
        Assert.Contains(transaction.Issues, i => i.Kind == TransactionIssueKind.WithoutTimestamp);
        Assert.Equal(TimeSpan.Zero, transaction.ObservedDuration);
    }

    [Fact]
    public void A_broken_rule_is_reported_and_the_others_still_work()
    {
        var result = Analyze([At(0, id: "A")], [.. CorrelationRule.Standard, Rule("Broken", true, 1, null, new CorrelationKeyPart([new("lower(")]))]);
        Assert.Single(result.Transactions);
        Assert.Contains(result.Notes, n => n.Contains("Broken"));
    }

    [Fact]
    public void The_result_does_not_depend_on_the_order_of_the_records()
    {
        var entries = Enumerable.Range(0, 200).Select(i => At(i, id: $"id{i % 40}", trace: i % 3 == 0 ? $"a{i % 40}" : null, service: $"s{i % 5}")).ToArray();
        string Describe(LogEntry[] e) => string.Join("\n", Analyze(e).Transactions.Select(t => $"{t.Id}|{string.Join(",", t.Confirmed.Select(m => m.Entry.RecordId))}"));
        var expected = Describe(entries);
        new Random(3).Shuffle(entries);
        Assert.Equal(expected, Describe(entries));
    }
}
