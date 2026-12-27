using LogDetective.Application.Search;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Tests;

public class TimeOrderTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Records_of_several_sources_become_one_timeline()
    {
        LogEntry[] entries = [Entry("a", "a1", 1), Entry("a", "a5", 5), Entry("b", "b0", 0), Entry("b", "b5", 5), Entry("b", "b7", 7)];
        Assert.Equal(["b0", "a1", "a5", "b5", "b7"], TimeOrder.Merge(entries)!.Select(e => e.Body));
    }

    [Fact]
    public void Files_of_one_source_are_origins_of_their_own()
    {
        LogEntry[] entries = [Entry("a", "x2", 2, "x.log"), Entry("a", "y1", 1, "y.log")];
        Assert.Equal(["y1", "x2"], TimeOrder.Merge(entries)!.Select(e => e.Body));
    }

    [Fact]
    public void A_record_without_a_time_stays_behind_its_predecessor()
    {
        LogEntry[] entries = [Entry("a", "a?", null), Entry("a", "a3", 3), Entry("a", "a3?", null), Entry("b", "b2", 2), Entry("b", "b4", 4)];
        Assert.Equal(["a?", "b2", "a3", "a3?", "b4"], TimeOrder.Merge(entries)!.Select(e => e.Body));
    }

    [Fact]
    public void The_order_of_a_single_file_is_not_changed() =>
        Assert.Null(TimeOrder.Merge([Entry("a", "2", 2, "x.log"), Entry("a", "1", 1, "x.log")]));

    [Fact]
    public void Ordered_records_are_not_copied() => Assert.Null(TimeOrder.Merge([Entry("a", "1", 1), Entry("b", "2", 2)]));

    private static LogEntry Entry(string source, string body, int? second, string? file = null) => new()
    {
        RecordId = source + body, SourceId = source, Body = body, Timestamp = second is { } s ? Start.AddSeconds(s) : null,
        Resource = file is null ? new Dictionary<string, object?>() : new Dictionary<string, object?> { ["log.file.path"] = file },
    };
}
