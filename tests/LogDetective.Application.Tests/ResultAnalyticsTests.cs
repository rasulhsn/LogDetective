using LogDetective.Application.Analytics;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Tests;

public class ResultAnalyticsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

    private static LogEntry Entry(string source, int minute, int severityNumber, string body = "ok", string? service = "api", string? exceptionType = null) => new()
    {
        RecordId = Guid.NewGuid().ToString("N"),
        SourceId = source,
        Timestamp = T0.AddMinutes(minute),
        SeverityNumber = severityNumber,
        Body = body,
        ServiceName = service,
        ExceptionType = exceptionType,
        StackTrace = exceptionType is null ? null : $"{exceptionType}: boom\n   at Foo.Bar()",
    };

    [Fact]
    public void Computes_volume_levels_and_top_services()
    {
        var entries = new List<LogEntry>
        {
            Entry("a", 0, 9), Entry("a", 1, 13), Entry("a", 30, 17, "db down", exceptionType: "System.TimeoutException"),
            Entry("a", 59, 9, service: "worker"), new() { RecordId = "x", SourceId = "a", Body = "no time" },
        };

        var report = ResultAnalytics.Compute(entries, maxBuckets: 60);

        Assert.Equal(5, report.TotalRecords);
        Assert.Equal(1, report.RecordsWithoutTimestamp);
        Assert.Equal(TimeSpan.FromMinutes(1), report.BucketSize);
        Assert.Equal(60, report.Volume.Count);
        Assert.Equal(4, report.Volume.Sum(b => b.Total));
        Assert.Equal(1, report.Volume[30].Errors);
        Assert.Equal(1, report.Volume[1].Warnings);
        Assert.Equal("api", report.Services[0].Name);
        Assert.Equal(3, report.Services[0].Count);
        Assert.Single(report.TopErrors);
    }

    [Theory]
    [InlineData(30, 60, 1)]
    [InlineData(3600, 60, 300)]
    [InlineData(3540, 60, 60)]
    [InlineData(86400, 60, 1800)]
    public void Bucket_size_keeps_the_chart_within_the_limit(int seconds, int maxBuckets, int expectedSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), ResultAnalytics.ChooseBucket(T0, T0.AddSeconds(seconds), maxBuckets));

    [Fact]
    public void Compares_sources_by_error_groups_and_coverage()
    {
        var entries = new List<LogEntry>
        {
            Entry("a", 0, 17, exceptionType: "System.TimeoutException"),
            Entry("a", 10, 17, exceptionType: "System.InvalidOperationException"),
            Entry("b", 5, 17, exceptionType: "System.TimeoutException"),
            Entry("b", 20, 17, exceptionType: "System.IO.IOException"),
            Entry("b", 21, 9),
        };

        var comparison = ResultAnalytics.Compare(entries, "a", "b");

        Assert.Equal(2, comparison.A.Records);
        Assert.Equal(3, comparison.B.Records);
        Assert.Single(comparison.InBoth);
        Assert.Single(comparison.OnlyInA);
        Assert.Single(comparison.OnlyInB);
        Assert.Equal(T0.AddMinutes(5), comparison.OverlapFrom);
        Assert.Equal(T0.AddMinutes(10), comparison.OverlapTo);
    }
}
