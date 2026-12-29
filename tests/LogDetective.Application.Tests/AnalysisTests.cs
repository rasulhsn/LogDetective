using System.Text;
using System.Text.Json;
using LogDetective.Application.Masking;
using LogDetective.Application.Common;
using LogDetective.Application.Correlation;
using LogDetective.Application.ErrorAnalysis;
using LogDetective.Application.Export;
using LogDetective.Application.Workspaces;
using LogDetective.Domain.Correlation;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Tests;

public class CorrelationEngineTests
{
    private readonly CorrelationEngine _engine = new();

    [Fact]
    public void Match_priority_is_trace_then_correlation_then_span_then_mapping()
    {
        Assert.Equal(CorrelationMatchKind.ExactTraceId, _engine.Match(TestData.Entry(traceId: "abc", correlationId: "abc"), "abc")!.Kind);
        Assert.Equal(CorrelationMatchKind.ExactCorrelationId, _engine.Match(TestData.Entry(correlationId: "abc"), "abc")!.Kind);
        Assert.Equal(CorrelationMatchKind.ExactSpanId, _engine.Match(TestData.Entry(spanId: "abc"), "abc")!.Kind);
        var mapped = _engine.Match(TestData.Entry(attributes: new Dictionary<string, object?> { ["X-Correlation-ID"] = "abc" }), "abc")!;
        Assert.Equal(CorrelationMatchKind.ConfiguredMapping, mapped.Kind);
        Assert.Equal("X-Correlation-ID", mapped.MatchedField);
        Assert.Null(_engine.Match(TestData.Entry(correlationId: "zzz"), "abc"));
    }

    [Fact]
    public void Guid_identifiers_match_across_formatting()
    {
        Assert.NotNull(_engine.Match(TestData.Entry(correlationId: "{3F2504E0-4F89-11D3-9A0C-0305E82C3301}"), "3f2504e04f8911d39a0c0305e82c3301"));
    }

    [Fact]
    public void User_mapped_fields_are_used()
    {
        var engine = new CorrelationEngine(new CorrelationOptions { AdditionalIdentifierFields = ["orderRef"] });
        Assert.NotNull(engine.Match(TestData.Entry(attributes: new Dictionary<string, object?> { ["orderRef"] = "o-1" }), "o-1"));
    }

    [Fact]
    public void Timeline_orders_by_utc_and_keeps_undated_separate()
    {
        var t = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
        var matches = new[]
        {
            new CorrelationMatch(TestData.Entry("late", timestamp: t.AddSeconds(5)), CorrelationMatchKind.ExactCorrelationId, "CorrelationId"),
            new CorrelationMatch(TestData.Entry("undated"), CorrelationMatchKind.ExactCorrelationId, "CorrelationId"),
            new CorrelationMatch(TestData.Entry("early", timestamp: new DateTimeOffset(2026, 12, 4, 13, 59, 0, TimeSpan.FromHours(4))), CorrelationMatchKind.ExactTraceId, "TraceId"),
        };

        var timeline = CorrelationEngine.BuildTimeline(matches);

        Assert.Equal(["early", "late"], timeline.Dated.Select(m => m.Entry.Body));
        Assert.Equal("undated", Assert.Single(timeline.Undated).Entry.Body);
        Assert.Null(timeline.Undated[0].Entry.Timestamp);
    }

    [Fact]
    public void Related_records_label_heuristics_as_unconfirmed()
    {
        var t = DateTimeOffset.UtcNow;
        var anchor = TestData.Entry("anchor", timestamp: t, correlationId: "c1", service: "api");
        var exact = TestData.Entry("exact", timestamp: t.AddMinutes(5), correlationId: "c1", service: "db");
        var nearby = TestData.Entry("nearby", timestamp: t.AddSeconds(2), service: "api");
        var far = TestData.Entry("far", timestamp: t.AddHours(1), service: "api");

        var related = _engine.FindRelated(anchor, [anchor, exact, nearby, far]);

        Assert.Equal(2, related.Count);
        Assert.True(related.Single(m => m.Entry.Body == "exact").IsConfirmed);
        var heuristic = related.Single(m => m.Entry.Body == "nearby");
        Assert.Equal(CorrelationMatchKind.Heuristic, heuristic.Kind);
        Assert.False(heuristic.IsConfirmed);
    }
}

public class ErrorGroupAccumulatorTests
{
    [Fact]
    public void Groups_similar_errors_and_tracks_statistics()
    {
        var acc = new ErrorGroupAccumulator();
        var t = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
        acc.Add(TestData.Entry("Order 1 not found", LogSeverity.Error, t, service: "orders", exceptionType: "NotFoundException") with { ExceptionMessage = "Order 1 not found", HostName = "h1" });
        acc.Add(TestData.Entry("Order 2 not found", LogSeverity.Error, t.AddMinutes(3), service: "orders", exceptionType: "NotFoundException") with { ExceptionMessage = "Order 2 not found", HostName = "h2" });
        acc.Add(TestData.Entry("Timeout calling bank", LogSeverity.Critical, t.AddMinutes(1), service: "payments", correlationId: "c-9"));
        acc.Add(TestData.Entry("All good", LogSeverity.Information, t));

        var groups = acc.Snapshot();

        Assert.Equal(2, groups.Count);
        Assert.Equal(3, acc.ErrorRecordCount);
        var top = groups[0];
        Assert.Equal(2, top.Count);
        Assert.Equal(t, top.FirstSeen);
        Assert.Equal(t.AddMinutes(3), top.LastSeen);
        Assert.Equal(["h1", "h2"], top.AffectedHosts);
        Assert.Equal(2, acc.GetRecords(top.Fingerprint).Count);
        Assert.Equal(2, top.Trend.Sum(p => p.Value));
        Assert.Contains("c-9", groups[1].RelatedCorrelationIds);
    }

    [Fact]
    public void Stored_records_are_bounded_but_counts_stay_exact()
    {
        var acc = new ErrorGroupAccumulator(new ErrorAnalysisOptions { MaxRecordsPerGroup = 3 });
        for (var i = 0; i < 10; i++)
        {
            acc.Add(TestData.Entry($"boom {i}", LogSeverity.Error));
        }

        var group = Assert.Single(acc.Snapshot());
        Assert.Equal(10, group.Count);
        Assert.Equal(3, acc.GetRecords(group.Fingerprint).Count);
        Assert.True(acc.IsTruncated(group.Fingerprint));
    }
}

public class LogExportServiceTests
{
    private readonly LogExportService _service = new();

    [Fact]
    public async Task Csv_escapes_quotes_newlines_and_formula_injection()
    {
        using var stream = new MemoryStream();
        var count = await _service.ExportAsync([TestData.Entry("line1\n\"quoted\", comma"), TestData.Entry("=HYPERLINK(\"x\")")], stream, ExportFormat.Csv, CancellationToken.None);

        var csv = Encoding.UTF8.GetString(stream.ToArray()).TrimStart('﻿');
        Assert.Equal(2, count);
        Assert.Contains("\"line1\n\"\"quoted\"\", comma\"", csv);
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", csv);
    }

    [Fact]
    public async Task Jsonl_writes_one_valid_object_per_line()
    {
        using var stream = new MemoryStream();
        var entries = Enumerable.Range(0, 5).Select(i => TestData.Entry($"m{i}", attributes: new Dictionary<string, object?> { ["n"] = (long)i, ["nested"] = new Dictionary<string, object?> { ["a"] = "b" } }));
        await _service.ExportAsync(entries, stream, ExportFormat.JsonLines, CancellationToken.None);

        var lines = Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Length);
        using var doc = JsonDocument.Parse(lines[3]);
        Assert.Equal("m3", doc.RootElement.GetProperty("body").GetString());
        Assert.Equal(3, doc.RootElement.GetProperty("attributes").GetProperty("n").GetInt64());
    }

    [Fact]
    public async Task Json_writes_an_array()
    {
        using var stream = new MemoryStream();
        await _service.ExportAsync([TestData.Entry("a"), TestData.Entry("b")], stream, ExportFormat.Json, CancellationToken.None);
        using var doc = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(2, doc.RootElement.GetArrayLength());
    }

    [Theory]
    [InlineData("out.csv", ExportFormat.Csv)]
    [InlineData("out.ndjson", ExportFormat.JsonLines)]
    [InlineData("out.json", ExportFormat.Json)]
    [InlineData("out.log", ExportFormat.Text)]
    public void Format_is_chosen_from_extension(string path, ExportFormat expected) =>
        Assert.Equal(expected, LogExportService.FormatFromPath(path));
}

public class SensitiveDataDetectorTests
{
    [Fact]
    public void Finds_common_secrets()
    {
        var findings = SensitiveValueScanner.Default.CountRecords(
        [
            TestData.Entry("login password=hunter2 ok"),
            TestData.Entry("Authorization: Bearer abcdefghijklmnop123"),
            TestData.Entry("contact jane.doe@contoso.com"),
            TestData.Entry("card 4111 1111 1111 1111"),
            TestData.Entry("nothing to see"),
        ]);

        Assert.Equal(1, findings["Password"]);
        Assert.Equal(1, findings["Authorization header"]);
        Assert.Equal(1, findings["E-mail address"]);
        Assert.Equal(1, findings["Payment card number"]);
    }

    [Fact]
    public void Mask_hides_secret_values()
    {
        var masked = SensitiveDataDetector.Mask("Server=db;User ID=sa;Password=P@ss;  api_key=abcdef123456 Bearer abcdefghijklmnop");
        Assert.DoesNotContain("P@ss", masked);
        Assert.DoesNotContain("abcdef123456", masked);
        Assert.DoesNotContain("abcdefghijklmnop", masked);
        Assert.Contains("Server=db", masked);
    }
}

public class WorkspaceSerializerTests
{
    [Fact]
    public void Export_never_contains_credential_references()
    {
        var now = DateTimeOffset.UtcNow;
        var source = new LogSource
        {
            Id = "s1", Name = "db", ProviderId = "sqlserver", Type = LogSourceType.SqlServer,
            Configuration = LogSourceConfiguration.From(("host", "db1")) with { CredentialReference = "secret:abc" },
        };
        var workspace = Workspace.Create("Incident", now).WithSource(source, now);

        var json = WorkspaceSerializer.Export(workspace);

        Assert.DoesNotContain("secret:abc", json);
        var imported = WorkspaceSerializer.Import(json);
        Assert.Equal("db1", imported.Sources[0].Configuration.Get("host"));
        Assert.Null(imported.Sources[0].Configuration.CredentialReference);
    }

    [Fact]
    public void Round_trip_preserves_workspace()
    {
        var now = DateTimeOffset.UtcNow;
        var workspace = Workspace.Create("W", now)
            .WithSavedQuery(new SavedQuery { Id = "q", Name = "errors", Definition = new QueryDefinition { Severities = ["Error"] } }, now);

        var copy = WorkspaceSerializer.Deserialize(WorkspaceSerializer.Serialize(workspace));

        Assert.Equal("errors", copy.SavedQueries[0].Name);
        Assert.Equal(["Error"], copy.SavedQueries[0].Definition.Severities);
    }

    [Fact]
    public void Import_rejects_garbage() =>
        Assert.Throws<InvalidDataException>(() => WorkspaceSerializer.Import("{ not json"));
}
