using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Application.Sources;
using LogDetective.Domain.Quality;
using LogDetective.Infrastructure.OpenTelemetry;
using Xunit.Abstractions;

namespace LogDetective.Infrastructure.Tests.Quality;

/// <summary>What the analyzer says about whole systems: the real weaknesses are found, and good logs are not criticised for nothing.</summary>
public class SyntheticLogTests(ITestOutputHelper output) : IDisposable
{
    private readonly QualityLab _lab = new();

    public void Dispose() => _lab.Dispose();

    private async Task<QualityAnalysis> Analyze(string profile, params (string Name, string Text)[] logs)
    {
        var provider = profile == "opentelemetry" ? OtlpSettings.ProviderId : FileSourceSettings.ProviderId;
        var result = await _lab.AnalyzeAsync(QualityProfiles.BuiltIn.Single(p => p.Id == profile), [.. logs.Select(l => _lab.Source(l.Name, l.Text, provider))]);
        output.WriteLine($"{profile}: {result.Score.Value:0.0} {result.Score.Grade}, coverage {result.Score.Coverage:P0}, {result.Records} records, {string.Join(", ", result.Frameworks)}");
        foreach (var f in result.Findings.OrderByDescending(f => f.PointsLost))
        {
            output.WriteLine($"  -{f.PointsLost,5:0.0} {f.RuleId} {f.Severity} {f.Affected}/{f.Applicable} {f.Title} | {string.Join("; ", f.Notes.Take(3).Select(n => n.Note))} | {f.Evidence.FirstOrDefault()?.Text.ReplaceLineEndings(" ")[..Math.Min(90, f.Evidence[0].Text.Length)]}");
        }

        Assert.DoesNotContain(result.Rules, r => r.Status == RuleStatus.Failed);
        return result;
    }

    private static void Has(QualityAnalysis analysis, params string[] rules) => Assert.All(rules, id => Assert.Contains(analysis.Findings, f => f.RuleId == id));

    private static void HasNot(QualityAnalysis analysis, params string[] rules) => Assert.All(rules, id => Assert.DoesNotContain(analysis.Findings, f => f.RuleId == id));

    [Fact]
    public async Task Console_output_of_AspNetCore()
    {
        var result = await Analyze("http", ("web", SyntheticLogs.AspNetCoreConsole(800)));
        Has(result, "TIME-001", "ERR-007", "CTX-001");
        Assert.True(result.Score.Value < 70);
    }

    [Fact]
    public async Task Serilog_with_request_logging_is_good()
    {
        var result = await Analyze("http", ("web", SyntheticLogs.Serilog(1_200)));
        Assert.True(result.Score.Value >= 90, $"{result.Score.Value}");
        Assert.Equal(QualityGrade.A, result.Score.Grade);
        Assert.Contains(result.Frameworks, f => f.Contains("Serilog"));
        Assert.DoesNotContain(result.Findings, f => f.Severity >= QualitySeverity.High);
    }

    [Fact]
    public async Task Kafka_consumer_in_text()
    {
        var result = await Analyze("events", ("billing", SyntheticLogs.KafkaConsumer(1_200)));
        Has(result, "TIME-003", "STR-001", "COR-001", "SEV-004", "CTX-012");
        HasNot(result, "SEC-001", "PII-002", "COR-013", "COR-010");
    }

    [Fact]
    public async Task Rabbit_consumer_with_context_is_good()
    {
        var result = await Analyze("events", ("mailer", SyntheticLogs.RabbitConsumer(900)));
        Assert.True(result.Score.Value >= 90, $"{result.Score.Value}");
        HasNot(result, "RDY-001", "RDY-002", "COR-010", "COR-011", "PII-001");
    }

    [Fact]
    public async Task Legacy_application()
    {
        var result = await Analyze("legacy", ("old", SyntheticLogs.Legacy(700)));
        Has(result, "SEC-001", "ERR-009", "CTX-014");
        HasNot(result, "STR-001", "TIME-007");
        Assert.True(result.Score.Critical > 0 && result.Score.Grade <= QualityGrade.C);
    }

    [Fact]
    public async Task OpenTelemetry_logs_are_good()
    {
        var result = await Analyze("opentelemetry", ("otel", SyntheticLogs.OpenTelemetry(900)));
        Assert.True(result.Score.Value >= 90, $"{result.Score.Value}");
        HasNot(result, "COR-003", "COR-004", "SEV-002", "TIME-003");
    }

    [Fact]
    public async Task OpenTelemetry_export_opened_as_a_text_file_is_not_judged()
    {
        var result = await Analyze("general", ("otel", SyntheticLogs.OpenTelemetry(300)));
        Assert.Null(result.Score.Value);
        Assert.DoesNotContain(result.Findings, f => f.Severity >= QualitySeverity.Low);
        Assert.Contains("not understood", result.Score.Remark);
        Assert.Contains(result.Limitations, l => l.Contains("do not fit the log format"));
    }

    [Fact]
    public async Task Java_exceptions_are_complete()
    {
        var result = await Analyze("production", ("shop", SyntheticLogs.JavaExceptions(1_000)));
        HasNot(result, "ERR-001", "ERR-002", "ERR-003", "ERR-004", "ERR-010");
        Has(result, "ERR-007", "STR-001");
    }

    [Fact]
    public async Task Worker_that_stops_silently()
    {
        var result = await Analyze("workers", ("import", SyntheticLogs.BackgroundWorker(1_000)));
        Has(result, "RDY-001");
        var silent = result.Findings.Single(f => f.RuleId == "RDY-001");
        Assert.InRange(silent.Share, 0.18, 0.22);
        HasNot(result, "COR-001", "RDY-004", "CTX-006");
    }

    [Fact]
    public async Task Service_that_loses_the_trace()
    {
        var result = await Analyze("microservices", [.. SyntheticLogs.Microservices(300).Select(s => (s.Key, s.Value))]);
        Has(result, "COR-013", "STR-003", "STR-005");
        Assert.Equal("payments", Assert.Single(result.Findings.Single(f => f.RuleId == "COR-013").Services, s => s.Affected > 0).Name);
        HasNot(result, "COR-007", "COR-009", "COR-012", "RDY-001", "TIME-011");
        var scores = result.Services.ToDictionary(s => s.Service, s => s.Score.Value);
        Assert.True(scores["payments"] < scores["orders"] && scores["payments"] < scores["gateway"]);
    }
}
