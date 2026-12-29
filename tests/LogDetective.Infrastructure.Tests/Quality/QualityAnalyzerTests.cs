using System.Text.Json;
using LogDetective.Application.Masking;
using LogDetective.Application.Quality;
using LogDetective.Application.Workspaces;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using static LogDetective.Infrastructure.Tests.Quality.QualityLab;

namespace LogDetective.Infrastructure.Tests.Quality;

public class QualityAnalyzerTests : IDisposable
{
    private readonly QualityLab _lab = new();

    public void Dispose() => _lab.Dispose();

    /// <summary>Everything except when and how long, as text.</summary>
    private static string Content(QualityAnalysis analysis) =>
        JsonSerializer.Serialize(analysis with { StartedAt = default, Duration = default }, WorkspaceSerializer.Options);

    private static RuleOutcome Rule(QualityAnalysis analysis, string id) => Assert.Single(analysis.Rules, r => r.RuleId == id);

    /// <summary>Several services with many different defects.</summary>
    private static string Mixed(int count, int seed = 0) => Lines(count, i => ((i + seed) % 9) switch
    {
        0 => Json(i, $"Order {i} received", fields: [("trace_id", Hex(i / 5, 32)), ("orderId", i)]),
        1 => Json(i, "Charging failed", "Error", ("exception", "System.IO.IOException: Disk is full\n   at Shop.Api.Post() in Api.cs:line 9")),
        2 => Json(i, "Card declined", "WARN", ("amount", i % 2 == 0 ? "12" : 12), ("service", "payments")),
        3 => Json(i, "x")[..30],
        4 => Json(i, $"Order {i} completed in {i % 90} ms", fields: [("trace_id", Hex(i / 5, 32)), ("http.method", "GET"), ("status_code", 200)]),
        5 => Json(i, "login password=Tr0ub4dor&3x", "Debug", ("service", "identity")),
        6 => Json(i, RuleCases.Words(i), fields: ("timestamp", Stamp(i, "yyyy-MM-dd HH:mm:ss"))),
        7 => Json(i, "mail to jane.doe@contoso.com", fields: [("user_name", "jane"), ("service", "mailer")]),
        _ => Json(i, $"Item {i} imported", fields: [("service", "worker"), ("job", "import")]),
    });

    [Fact]
    public async Task Result_does_not_depend_on_threads_or_batches()
    {
        var text = Mixed(3_000);
        var expected = Content(await _lab.AnalyzeAsync(text));
        foreach (var options in new[] { new QualityOptions { Workers = 1, BatchSize = 3_000 }, new QualityOptions { Workers = 8, BatchSize = 7 } })
        {
            using var other = new QualityLab(options);
            Assert.Equal(expected, Content(await other.AnalyzeAsync(text)));
        }
    }

    [Fact]
    public async Task Several_analyses_at_once_do_not_disturb_each_other()
    {
        var sources = Enumerable.Range(0, 6).Select(i => _lab.Source($"s{i}", Mixed(600, i))).ToArray();
        var alone = new List<string>();
        foreach (var source in sources)
        {
            alone.Add(Content(await _lab.AnalyzeAsync(null, source)));
        }

        var together = await Task.WhenAll(sources.Select(s => Task.Run(() => _lab.AnalyzeAsync(null, s))));
        Assert.Equal(alone, together.Select(Content));
    }

    [Fact]
    public async Task Result_contains_no_secret()
    {
        string[] secrets = ["Tr0ub4dor", "9f8e7d6c5b4a", "ya29.a0AfH6", "1//0gLxK9v", "c2hvcDpTM2Ny", "dBjftJeZ4CVPmB92K27", "Zx9!kLm2Qp", "s3k9dLq2ZxVb7", "MIIEpAIBAAKCAQEA", "Kj8sH2nQpZ7rTb5x", "7788-AB-9911", "jane.doe", "901820", "4539 1488", "536-90"];
        foreach (var test in RuleCases.All.Where(c => c.RuleId.StartsWith("SEC", StringComparison.Ordinal) || c.RuleId.StartsWith("PII", StringComparison.Ordinal)))
        {
            Assert.True(secrets.Any(s => test.Bad["app"].Contains(s)), test.RuleId);
            var content = Content(await _lab.AnalyzeAsync(test.Bad["app"], test.Profile));
            Assert.All(secrets, s => Assert.DoesNotContain(s, content));
        }
    }

    [Fact]
    public async Task One_defect_is_counted_by_one_rule()
    {
        // Damaged records: only the rule for damaged records.
        var damaged = await _lab.AnalyzeAsync(Lines(100, i => i % 4 == 0 ? Json(i, "x")[..30] : Json(i * 1.013, "Order accepted")));
        Assert.Equal(["STR-002"], damaged.Findings.Where(f => f.Score < 100).Select(f => f.RuleId).Where(id => id.StartsWith("STR") || id.StartsWith("SEV") || id.StartsWith("TIME") || id.StartsWith("CTX")));

        // Errors without an identifier: not once more as records without an identifier.
        var errors = await _lab.AnalyzeAsync(Lines(100, i => Json(i, $"Order {i} failed", i % 4 == 0 ? "Error" : "Information", ("http.method", "GET"), i % 4 == 0 ? ("orderId", i) : ("trace_id", Hex(i, 32)))));
        Assert.True(Rule(errors, "ERR-007").IsFinding);
        Assert.Equal(RuleStatus.Passed, Rule(errors, "COR-001").Status);
    }

    [Fact]
    public async Task Cancelled_analysis_reports_what_it_has_and_says_so()
    {
        var source = _lab.Source("app", Mixed(60_000));
        using var stop = new CancellationTokenSource();
        var result = await _lab.Analyzer.AnalyzeAsync(Request(null, source), new Callback(p =>
        {
            if (p.RecordsAnalyzed > 0)
            {
                stop.Cancel();
            }
        }), stop.Token);

        Assert.False(result.IsComplete);
        Assert.InRange(result.Records, 1, 59_999);
        Assert.Contains(result.Limitations, l => l.Contains("cancelled"));
        Assert.Equal(result.Records, result.Volume.Records);
    }

    [Fact]
    public async Task Cancelled_before_the_first_record_gives_no_result()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _lab.Analyzer.AnalyzeAsync(Request(null, _lab.Source("app", Mixed(100))), null, stop.Token));
    }

    [Fact]
    public async Task Sample_keeps_whole_operations_and_is_reproducible()
    {
        var source = _lab.Source("app", Lines(8_000, i => Json(i * 0.1, i % 4 == 0 ? $"Order {i} received" : i % 4 == 3 ? "Order completed" : "Checking stock", fields: ("trace_id", Hex(i / 4, 32)))));
        var request = Request(null, source) with { Mode = QualityMode.Sample, SampleShare = 0.2 };
        var result = await _lab.Analyzer.AnalyzeAsync(request, null, CancellationToken.None);

        Assert.Equal(Content(result), Content(await _lab.Analyzer.AnalyzeAsync(request, null, CancellationToken.None)));
        Assert.InRange(result.Records, 1_200, 2_000);
        Assert.Equal(8_000, result.Scope.RecordsRead);
        Assert.Equal(RuleStatus.Passed, Rule(result, "RDY-001").Status);
        Assert.Contains(result.Limitations, l => l.Contains("sample"));
        Assert.All(result.Rules.Where(r => r.Status == RuleStatus.Passed), r => Assert.True(r.IsEstimated));
    }

    [Fact]
    public async Task Quick_scan_reads_only_the_beginning()
    {
        var result = await _lab.Analyzer.AnalyzeAsync(Request(null, _lab.Source("app", Mixed(2_000))) with { Mode = QualityMode.Quick, QuickRecords = 300 }, null, CancellationToken.None);
        Assert.Equal(300, result.Records);
        Assert.Contains(result.Limitations, l => l.Contains("300"));
    }

    [Fact]
    public async Task Unreadable_source_makes_the_result_incomplete()
    {
        var missing = _lab.Source("gone", "x") with { Configuration = LogSourceConfiguration.From(("paths", "C:/does/not/exist.log")) };
        var result = await _lab.AnalyzeAsync(null, _lab.Source("app", Mixed(300)), missing);
        Assert.False(result.IsComplete);
        Assert.Contains(result.Limitations, l => l.Contains("gone"));
        Assert.Equal(300, result.Records);
    }

    [Fact]
    public async Task Few_records_give_insufficient_data()
    {
        var result = await _lab.AnalyzeAsync(Lines(8, i => Json(i, "Order accepted")));
        Assert.Null(result.Score.Value);
        Assert.Contains("8", result.Score.Remark);
    }

    [Fact]
    public async Task Service_period_and_version_limit_the_records()
    {
        var source = _lab.Source("app", Lines(400, i => Json(i, "Order accepted", fields: [("service", i % 2 == 0 ? "orders" : "billing"), ("version", i < 200 ? "1.0" : "2.0")])));
        async Task<long> Count(Func<QualityRequest, QualityRequest> change) => (await _lab.Analyzer.AnalyzeAsync(change(Request(null, source)), null, CancellationToken.None)).Records;

        Assert.Equal(200, await Count(r => r with { Service = "Billing" }));
        Assert.Equal(200, await Count(r => r with { Version = "2.0" }));
        Assert.Equal(100, await Count(r => r with { Version = "2.0", Service = "orders" }));
        Assert.Equal(51, await Count(r => r with { Query = new LogQuery { From = T0.AddSeconds(50), To = T0.AddSeconds(100) } }));
    }

    [Fact]
    public async Task Live_session_ends_with_the_same_result_as_a_full_analysis()
    {
        var source = _lab.Source("app", Mixed(1_500));
        var records = new List<LogEntry>();
        await foreach (var e in _lab.Get<IEnumerable<Application.Abstractions.ILogSourceConnector>>().First(c => c.ProviderId == source.ProviderId).QueryAsync(source.Id, source.Configuration, new LogQuery(), CancellationToken.None))
        {
            records.Add(e);
        }

        var request = Request(null, source) with { Records = records };
        var session = _lab.Analyzer.StartSession(request with { Mode = QualityMode.Continuous });
        foreach (var part in records.Chunk(37))
        {
            session.Add(part);
            _ = session.Current(withOperations: false, CancellationToken.None);
        }

        var full = await _lab.Analyzer.AnalyzeAsync(request, null, CancellationToken.None);
        var live = session.Current(withOperations: true, CancellationToken.None);
        Assert.Equal(Content(full), Content(live with { Scope = live.Scope with { Mode = QualityMode.Full } }));
    }

    [Fact]
    public async Task Masked_records_make_the_search_for_secrets_unavailable()
    {
        var masker = _lab.Get<SensitiveDataMasker>();
        masker.Configure(new MaskingOptions { IsEnabled = true });
        var records = Enumerable.Range(0, 50).Select(i => new LogEntry { RecordId = $"{i}", SourceId = "s", Body = "password=***", Timestamp = T0.AddSeconds(i) }).ToList();
        var result = await _lab.Analyzer.AnalyzeAsync(Request(null) with { Records = records }, null, CancellationToken.None);
        Assert.All(result.Rules.Where(r => r.Category == QualityCategory.Security), r => Assert.Equal(RuleStatus.Unavailable, r.Status));
        Assert.Contains(result.Limitations, l => l.Contains("Masking"));
    }

    [Fact]
    public async Task Profile_settings_reach_the_rules()
    {
        var text = Lines(100, i => Json(i, "Order accepted", i % 2 == 0 ? "AUDIT" : "Information", ("x-trace", Hex(i, 32)), ("http.method", "GET"), ("service", i % 4 < 2 ? "orders" : "billing")));
        var before = await _lab.AnalyzeAsync(text);
        Assert.True(Rule(before, "COR-001").IsFinding && Rule(before, "SEV-002").IsFinding);

        var profile = QualityProfiles.General with
        {
            FieldAliases = new Dictionary<string, IReadOnlyList<string>> { ["trace_id"] = ["x-trace"] },
            SeverityMappings = new Dictionary<string, LogSeverity> { ["audit"] = LogSeverity.Information },
            Exceptions = [new QualityException("NOI-003", "billing")],
            Rules = [new QualityRuleSettings { RuleId = "NOI-010", IsEnabled = false }],
        };
        var after = await _lab.AnalyzeAsync(text, profile);
        Assert.Equal(RuleStatus.Passed, Rule(after, "COR-001").Status);
        Assert.Equal(RuleStatus.Passed, Rule(after, "SEV-002").Status);
        Assert.Equal(RuleStatus.Disabled, Rule(after, "NOI-010").Status);
        Assert.DoesNotContain(Rule(after, "NOI-003").Services, s => s.Name == "billing");
    }

    [Theory]
    [InlineData(30)]
    [InlineData(120)]
    public async Task A_finding_keeps_as_many_examples_as_the_workspace_says(int limit)
    {
        // One service writes nearly everything; the others come late and must still be represented.
        var source = _lab.Source("app", Lines(600, i => Json(i, "Order accepted", "AUDIT", ("service", i < 550 ? "orders" : i % 2 == 0 ? "billing" : "stock"))));
        var request = QualityLab.Request(null, source);
        request = request with { Workspace = request.Workspace with { Quality = new QualitySettings { EvidenceLimit = limit } } };
        var evidence = Rule(await _lab.Analyzer.AnalyzeAsync(request, null, CancellationToken.None), "SEV-002").Evidence;
        Assert.Equal(limit, evidence.Count);
        Assert.Equal(evidence.Count, evidence.Select(e => e.RecordId).Distinct().Count());
        Assert.Equal(evidence.OrderBy(e => e.Time), evidence);
        Assert.All(["billing", "stock"], service => Assert.True(evidence.Count(e => e.Service == service) >= 5));

        using var other = new QualityLab(new QualityOptions { BatchSize = 7 });
        var same = Rule(await other.Analyzer.AnalyzeAsync(request, null, CancellationToken.None), "SEV-002").Evidence;
        Assert.Equal(evidence, same);
    }

    [Fact]
    public async Task Changed_weights_need_no_second_pass()
    {
        var source = _lab.Source("app", Mixed(900));
        var before = QualityProfiles.General;
        var after = before with { Weights = new Dictionary<QualityCategory, double> { [QualityCategory.Security] = 60 } };
        after = after.WithRule(new QualityRuleSettings { RuleId = "SEV-003", Weight = 5, Values = new Dictionary<string, string> { ["limit"] = "10" } });
        var rescored = _lab.Analyzer.Rescore(await _lab.AnalyzeAsync(before, source), before, after);
        var measured = await _lab.AnalyzeAsync(after, source);
        Assert.Equal(Content(measured), Content(rescored! with { Scope = measured.Scope }));
        Assert.Null(_lab.Analyzer.Rescore(measured, after, after with { MinimumSample = 5 }));
    }

    [Fact]
    public async Task Added_rule_runs_and_a_faulty_one_stops_nothing()
    {
        static QualityRuleInfo Info(string id) => new() { Id = id, Title = id, Description = "d", Category = QualityCategory.Context, Severity = QualitySeverity.Low, Applicability = "a", Impact = "i", Recommendation = "r", Verification = "v" };
        using var lab = new QualityLab(more:
        [
            QualityRule.ForRecords(Info("OWN-001"), r => RuleVerdict.Of(!r.FirstLine.StartsWith("Order", StringComparison.Ordinal))),
            QualityRule.ForRecords(Info("OWN-002"), r => throw new InvalidOperationException("password=Tr0ub4dor&3x")),
            new QualityRule(Info("OWN-003"), _ => throw new InvalidOperationException("no start")),
            new QualityRule(Info("OWN-004"), c => c.Finish(_ => throw new InvalidOperationException("no end"))),
        ]);
        var result = await lab.AnalyzeAsync(Lines(50, i => Json(i, "Order accepted")));
        Assert.Equal(50, Rule(result, "OWN-001").Affected);
        Assert.All(new[] { "OWN-002", "OWN-003", "OWN-004" }, id => Assert.Equal(RuleStatus.Failed, Rule(result, id).Status));
        Assert.DoesNotContain("Tr0ub4dor", Rule(result, "OWN-002").Reason);
        Assert.NotNull(result.Score.Value);
    }

    [Fact]
    public async Task Discovered_schema_describes_every_field()
    {
        var result = await _lab.AnalyzeAsync(Lines(200, i => Json(i, "x", fields:
            [("orderId", i), ("amount", i % 4 == 0 ? "a" : 1.5), ("coupon", i % 2 == 0 ? null : ""), ("customer", new { email = "jane.doe@contoso.com", tier = i % 3 }), ("service", i < 100 ? "orders" : "billing")])));
        var fields = result.Fields.ToDictionary(f => f.Path);

        Assert.Equal((200, 1.0, false), (fields["orderId"].Records, fields["orderId"].Presence, fields["orderId"].HasConflict));
        Assert.InRange(fields["orderId"].Distinct, 190, 210);
        Assert.True(fields["amount"].HasConflict);
        Assert.Equal((0.5, 0.5), (fields["coupon"].NullShare, fields["coupon"].EmptyShare));
        Assert.Equal(3, fields["customer.tier"].Distinct);
        Assert.True(fields["customer.tier"].IsNested);
        Assert.Equal(["billing", "orders"], fields["orderId"].Services.Select(s => s.Service).Order());
        Assert.Equal(T0, fields["orderId"].First);
        Assert.All(fields["customer.email"].Examples, e => Assert.DoesNotContain("jane", e));
    }

    private sealed class Callback(Action<QualityProgress> action) : IProgress<QualityProgress>
    {
        public void Report(QualityProgress value) => action(value);
    }
}
