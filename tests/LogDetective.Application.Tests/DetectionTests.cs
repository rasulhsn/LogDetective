using LogDetective.Application.Detection;
using LogDetective.Domain.Detection;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogDetective.Application.Tests;

public class DetectionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly DetectionEngine Engine = new ServiceCollection()
        .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
        .AddLogDetectiveApplication()
        .BuildServiceProvider()
        .GetRequiredService<DetectionEngine>();

    private static LogEntry At(double seconds, string body = "work", LogSeverity level = LogSeverity.Information, string service = "orders", string? trace = null, params (string, object?)[] fields) =>
        TestData.Entry(body, level, T0.AddSeconds(seconds), traceId: trace, service: service, correlationId: fields.FirstOrDefault(f => f.Item1 == "correlation").Item2 as string,
            attributes: fields.Where(f => f.Item1 != "correlation").ToDictionary(f => f.Item1, f => f.Item2));

    private static Task<DetectionReport> RunAsync(IEnumerable<LogEntry> entries, Func<Workspace, Workspace>? change = null) =>
        Engine.RunAsync(entries.ToList(), (change ?? (w => w))(Workspace.Create("w", T0)), CancellationToken.None);

    private static async Task<IReadOnlyList<Finding>> FindAsync(string detector, IEnumerable<LogEntry> entries, params (string Key, string Value)[] settings)
    {
        var report = await RunAsync(entries, w => w with { Detectors = [new DetectorSettings { DetectorId = detector, Values = settings.ToDictionary(s => s.Key, s => s.Value) }] });
        Assert.All(report.Runs, r => Assert.Null(r.Problem));
        return report.Findings.Where(f => f.DetectorId == detector).ToList();
    }

    [Fact]
    public async Task Ordinary_logs_have_no_findings()
    {
        var report = await RunAsync(Enumerable.Range(0, 2000).Select(i => At(i, $"Order {i} handled", fields: ("duration_ms", (object?)(20L + (i % 5))))));
        Assert.Empty(report.Findings);
        Assert.Equal(("Order <*> handled", 2000L), (Assert.Single(report.Templates).Text, report.Templates[0].Count));
        Assert.All(report.Runs, r => Assert.Null(r.Problem));
    }

    [Fact]
    public async Task Nothing_loaded_is_not_an_error()
    {
        var report = await RunAsync([]);
        Assert.Empty(report.Findings);
        Assert.All(report.Runs, r => Assert.Null(r.Problem));
        Assert.Empty((await RunAsync([TestData.Entry("no time")])).Findings);
    }

    [Fact]
    public async Task Slow_operation_is_compared_with_the_same_operation()
    {
        var records = Enumerable.Range(0, 30).Select(i => At(i, $"query {i}", fields: ("duration_ms", (object?)(i == 7 ? 5000L : 100L))));
        var finding = Assert.Single(await FindAsync("latency", records));
        Assert.Equal(FindingBasis.Statistical, finding.Basis);
        Assert.Equal("query 7", Assert.Single(finding.Evidence).Body);
        Assert.Empty(await FindAsync("latency", records.Take(8)));
        Assert.Empty(await FindAsync("latency", records, ("factor", "100")));
    }

    [Fact]
    public async Task Repetitions_must_be_close_together_and_in_one_transaction()
    {
        LogEntry[] Calls(double gap, Func<int, string> trace) => Enumerable.Range(0, 5).Select(i => At(i * gap, $"calling payment attempt {i}", trace: trace(i))).ToArray();
        var storm = Assert.Single(await FindAsync("retry-storm", Calls(1, _ => "aa01")));
        Assert.Contains("5 times", storm.Title);
        Assert.Equal(5, storm.EvidenceCount);
        Assert.Empty(await FindAsync("retry-storm", Calls(50, _ => "aa01"), ("window", "10s")));
        Assert.Empty(await FindAsync("retry-storm", Calls(1, i => $"aa0{i}")));
    }

    [Fact]
    public async Task Duplicates_need_the_same_text_and_key()
    {
        LogEntry Pay(double at, string text, string key) => At(at, text, fields: ("correlation", key));
        var finding = Assert.Single(await FindAsync("duplicates", [Pay(0, "charged 10", "a"), Pay(5, "charged 10", "a"), Pay(6, "charged 10", "b"), Pay(7, "charged 20", "a")]));
        Assert.Equal(2, finding.EvidenceCount);
        Assert.Contains("delivered twice", finding.Description);
        Assert.Empty(await FindAsync("duplicates", [Pay(0, "charged", "a"), Pay(900, "charged", "a")]));
    }

    [Fact]
    public async Task Burst_covers_neighbouring_intervals()
    {
        var records = Enumerable.Range(0, 60).Select(i => At(i * 60, "ok"))
            .Concat(Enumerable.Range(0, 20).Select(i => At(1800 + (i * 5), "failed", LogSeverity.Error)));
        var finding = Assert.Single(await FindAsync("error-burst", records));
        Assert.Equal((20L, FindingBasis.Statistical), (finding.EvidenceCount, finding.Basis));
        Assert.Equal(T0.AddSeconds(1800), finding.Start);
    }

    [Fact]
    public async Task Propagation_is_only_a_suspicion()
    {
        var finding = Assert.Single(await FindAsync("propagation",
            [At(0, "timeout", LogSeverity.Error, "db", "bb01"), At(1, "failed", LogSeverity.Error, "orders", "bb01"), At(2, "502", LogSeverity.Error, "web", "bb01")]));
        Assert.Equal(FindingBasis.SuspectedCause, finding.Basis);
        Assert.Equal("db", finding.Service);
        Assert.Contains("db → orders → web", finding.Title);
        Assert.Contains("Only the order of time", finding.Description);
    }

    [Fact]
    public async Task New_error_appears_after_a_quiet_beginning()
    {
        var records = Enumerable.Range(0, 100).Select(i => At(i, "ok")).Append(At(1, "old problem", LogSeverity.Error)).Append(At(80, "old problem", LogSeverity.Error)).Append(At(70, "new problem", LogSeverity.Error));
        var finding = Assert.Single(await FindAsync("first-seen", records));
        Assert.Equal("new problem", finding.Evidence[0].Body);
    }

    [Fact]
    public async Task Versions_are_compared_when_the_difference_is_clear()
    {
        IEnumerable<LogEntry> Version(string version, int start, int errorEvery) =>
            Enumerable.Range(0, 200).Select(i => At(start + i, "handled", i % errorEvery == 0 ? LogSeverity.Error : LogSeverity.Information, fields: ("version", (object?)version)));
        var worse = Assert.Single(await FindAsync("deployment", Version("1.0", 0, 100).Concat(Version("1.1", 300, 4))));
        Assert.Contains("1.1: more errors than 1.0", worse.Title);
        Assert.Contains("does not prove", worse.Description);
        Assert.Empty(await FindAsync("deployment", Version("1.0", 0, 50).Concat(Version("1.1", 300, 40))));
    }

    [Fact]
    public async Task Gap_is_judged_by_the_usual_pauses()
    {
        var records = Enumerable.Range(0, 50).Select(i => At(i < 25 ? i : i + 600, "beat"));
        Assert.Contains("orders: no records for", Assert.Single(await FindAsync("missing-interval", records)).Title);
        Assert.Empty(await FindAsync("missing-interval", Enumerable.Range(0, 50).Select(i => At(i * 300, "beat"))));
    }

    [Fact]
    public async Task Volume_reports_peaks_and_silence_of_a_pattern()
    {
        var records = Enumerable.Range(0, 30).SelectMany(minute => Enumerable.Range(0, minute == 10 ? 200 : minute == 20 ? 0 : 30).Select(i => At((minute * 60) + (i * 0.2), $"heartbeat {i}")));
        var findings = await FindAsync("volume", records);
        Assert.Contains(findings, f => f.Title.StartsWith("Many more") && f.EvidenceCount == 200);
        Assert.Contains(findings, f => f.Title.StartsWith("Far fewer") && f.EvidenceCount == 0);
        Assert.Equal(2, findings.Count);
    }

    [Fact]
    public async Task Rare_warning_stands_out()
    {
        var records = Enumerable.Range(0, 600).Select(i => At(i, $"request {i}")).Append(At(10, "certificate expires soon", LogSeverity.Warning));
        Assert.Contains("certificate", Assert.Single(await FindAsync("rare", records)).Title);
    }

    [Fact]
    public async Task Own_rules_report_rows_and_a_broken_rule_does_not_stop_the_others()
    {
        DetectionRule Rule(string id, string query) => new() { Id = id, Name = id, Query = query, Severity = FindingSeverity.Critical };
        var report = await RunAsync([At(0, "boom", LogSeverity.Error), At(1)], w => w with
        {
            DetectionRules =
            [
                Rule("records", "FROM all_sources WHERE level = \"Error\""), Rule("groups", "FROM all_sources GROUP BY service WHERE count > 1"),
                Rule("broken", "FROM all_sources WHERE"), Rule("off", "FROM all_sources") with { IsEnabled = false },
            ],
        });
        Assert.Equal("boom", report.Findings.Single(f => f.DetectorName == "records").Evidence[0].Body);
        Assert.Contains("service = orders", report.Findings.Single(f => f.DetectorName == "groups").Description);
        Assert.NotNull(report.Runs.Single(r => r.Name == "broken").Problem);
        Assert.DoesNotContain(report.Runs, r => r.Name == "off");
    }

    [Fact]
    public async Task Wrong_setting_is_named()
    {
        var report = await RunAsync([At(0)], w => w with { Detectors = [new DetectorSettings { DetectorId = "latency", Values = new Dictionary<string, string> { ["minimum"] = "soon" } }] });
        Assert.Contains("Ignore below", report.Runs.Single(r => r.DetectorId == "latency").Problem);
        report = await RunAsync([At(0)], w => w with { Detectors = [new DetectorSettings { DetectorId = "latency", IsEnabled = false }] });
        Assert.DoesNotContain(report.Runs, r => r.DetectorId == "latency");
    }

    [Fact]
    public void Miner_groups_by_shape_and_stays_bounded()
    {
        var miner = new TemplateMiner(maxTemplates: 3);
        foreach (var text in new[] { "user alice logged in", "user bob logged in", "user carol logged out now", "disk full on /dev/sda1", "", "one more kind here please" })
        {
            miner.Add(TestData.Entry(text));
        }

        Assert.Equal(3, miner.Templates.Count);
        Assert.Equal("user alice logged in", miner.Templates[0].Text);
        Assert.True(miner.Unassigned > 0);

        var orders = new TemplateMiner();
        orders.Add(TestData.Entry("Order 1 received"));
        orders.Add(TestData.Entry("Order 1 shipped"));
        Assert.Equal(["Order <*> received", "Order <*> shipped"], orders.Templates.Select(t => t.Text));

        var values = new TemplateMiner();
        values.Add(TestData.Entry("request took=12 ms from alice host"));
        values.Add(TestData.Entry("request took=99 ms from bob host"));
        Assert.Equal("request took=<*> ms from <*> host", Assert.Single(values.Templates).Text);
    }

    [Fact]
    public async Task Cancellation_stops_the_run() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Engine.RunAsync([At(0)], Workspace.Create("w", T0), new CancellationToken(true)));
}
