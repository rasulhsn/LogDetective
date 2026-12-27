using LogDetective.Application.Abstractions;
using LogDetective.Application.Settings;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Security;
using LogDetective.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogDetective.Infrastructure.Tests;

public class TimestampParserTests
{
    [Theory]
    [InlineData("2026-12-04T10:00:00Z", 10, 0)]
    [InlineData("2026-12-04 10:00:00,250", 10, 0)]
    [InlineData("2026-12-04T12:00:00+02:00", 10, 0)]
    [InlineData("2026-12-04 12:00:00 +0200", 10, 0)]
    [InlineData("1796378400", 10, 0)]
    [InlineData("1796378400000", 10, 0)]
    public void Parses_common_formats_to_the_same_instant(string text, int utcHour, int utcMinute)
    {
        Assert.True(TimestampParser.TryParse(text, assumeUtc: true, out var value));
        Assert.Equal(utcHour, value.UtcDateTime.Hour);
        Assert.Equal(utcMinute, value.UtcDateTime.Minute);
    }

    [Fact]
    public void Keeps_original_offset()
    {
        Assert.True(TimestampParser.TryParse("2026-12-04T14:00:00+04:00", true, out var value));
        Assert.Equal(TimeSpan.FromHours(4), value.Offset);
    }

    [Fact]
    public void Unzoned_timestamps_follow_the_configured_assumption()
    {
        Assert.True(TimestampParser.TryParse("2026-06-01 10:00:00", assumeUtc: true, out var utc));
        Assert.Equal(TimeSpan.Zero, utc.Offset);
        Assert.True(TimestampParser.TryParse("2026-06-01 10:00:00", assumeUtc: false, out var local));
        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 6, 1, 10, 0, 0)), local.Offset);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("42")]
    [InlineData("")]
    public void Rejects_non_timestamps(string text) => Assert.False(TimestampParser.TryParse(text, true, out _));
}

public class FormatDetectorTests
{
    [Fact]
    public void Detects_json_lines() =>
        Assert.Equal(JsonLinesParser.ParserId, FormatDetector.Detect(["{\"a\":1}", "{\"b\":2}"], "x.log").ParserId);

    [Fact]
    public void Detects_csv() =>
        Assert.Equal(CsvParser.ParserId, FormatDetector.Detect(["Timestamp,Level,Message", "2026-12-04,Error,x", "2026-12-04,Info,y"], "x.csv").ParserId);

    [Fact]
    public void Detects_headered_text_with_confidence()
    {
        var detection = FormatDetector.Detect(
        [
            "2026-12-04 10:00:00 INFO start",
            "2026-12-04 10:00:01 ERROR failed",
            "System.Exception: x",
            "   at A.B()",
        ], "app.log");

        Assert.Equal(PlainTextParser.ParserId, detection.ParserId);
        Assert.True(detection.HeaderMode);
        Assert.True(detection.IsConfident);
    }

    [Fact]
    public void Microsoft_console_format_is_recognised()
    {
        var detection = FormatDetector.Detect(
        [
            "info: Microsoft.Hosting.Lifetime[14]",
            "      Now listening on: http://localhost:5000",
            "fail: Microsoft.AspNetCore.Server.Kestrel[13]",
            "      Connection id \"0HM\": An unhandled exception was thrown",
        ], "console.log");

        Assert.True(detection.HeaderMode);
    }
}

public class SqliteStorageTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly SqliteDatabase _database;

    public SqliteStorageTests()
    {
        _database = new SqliteDatabase(Path.Combine(_dir.Path, "test.db"), NullLogger<SqliteDatabase>.Instance);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _dir.Dispose();
    }

    [Fact]
    public async Task Workspace_round_trips_and_lists()
    {
        var repo = new SqliteWorkspaceRepository(_database);
        var now = DateTimeOffset.UtcNow;
        var source = new LogSource
        {
            Id = "s", Name = "files", ProviderId = "file", Type = LogSourceType.File,
            Configuration = LogSourceConfiguration.From(("paths", @"C:\logs\app.log")),
        };
        var workspace = Workspace.Create("Incident 42", now).WithSource(source, now);

        await repo.SaveAsync(workspace, CancellationToken.None);
        await repo.SaveAsync(workspace with { Name = "Incident 42 (renamed)" }, CancellationToken.None);

        var loaded = await repo.GetAsync(workspace.Id, CancellationToken.None);
        Assert.Equal("Incident 42 (renamed)", loaded!.Name);
        Assert.Equal(@"C:\logs\app.log", loaded.Sources[0].Configuration.Get("paths"));

        var summary = Assert.Single(await repo.ListAsync(CancellationToken.None));
        Assert.Equal(1, summary.SourceCount);

        await repo.DeleteAsync(workspace.Id, CancellationToken.None);
        Assert.Null(await repo.GetAsync(workspace.Id, CancellationToken.None));
    }

    [Fact]
    public async Task Query_history_deduplicates_and_orders_newest_first()
    {
        var store = new SqliteActivityStore(_database);
        await store.AddQueryHistoryAsync("w", new QueryDefinition { SearchText = "a" }, CancellationToken.None);
        await store.AddQueryHistoryAsync("w", new QueryDefinition { SearchText = "b" }, CancellationToken.None);
        await store.AddQueryHistoryAsync("w", new QueryDefinition { SearchText = "a" }, CancellationToken.None);

        var history = await store.GetQueryHistoryAsync("w", 10, CancellationToken.None);

        Assert.Equal(["a", "b"], history.Select(h => h.Query.SearchText));
    }

    [Fact]
    public async Task Recent_items_upsert()
    {
        var store = new SqliteActivityStore(_database);
        var t = DateTimeOffset.UtcNow;
        await store.AddRecentItemAsync(new RecentItem(RecentItemKind.File, @"C:\a.log", "a.log", t), CancellationToken.None);
        await store.AddRecentItemAsync(new RecentItem(RecentItemKind.File, @"C:\b.log", "b.log", t.AddSeconds(1)), CancellationToken.None);
        await store.AddRecentItemAsync(new RecentItem(RecentItemKind.File, @"C:\a.log", "a.log", t.AddSeconds(2)), CancellationToken.None);

        var items = await store.GetRecentItemsAsync(RecentItemKind.File, 10, CancellationToken.None);

        Assert.Equal(["a.log", "b.log"], items.Select(i => i.DisplayName));
    }

    [Fact]
    public async Task Settings_persist()
    {
        var store = new SqliteSettingsStore(_database, NullLogger<SqliteSettingsStore>.Instance);
        Assert.Equal(AppTheme.Dark, (await store.LoadAsync(CancellationToken.None)).Theme);

        await store.SaveAsync(new AppSettings { Theme = AppTheme.Light, MaxResults = 1234 }, CancellationToken.None);

        var loaded = await store.LoadAsync(CancellationToken.None);
        Assert.Equal(AppTheme.Light, loaded.Theme);
        Assert.Equal(1234, loaded.MaxResults);
    }

    [Fact]
    public async Task Secrets_are_protected_at_rest()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var store = new DpapiSecretStore(_database);
        var reference = await store.StoreAsync("s3cr3t-value", null, CancellationToken.None);

        Assert.Equal("s3cr3t-value", await store.GetAsync(reference, CancellationToken.None));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(_dir.Path, "test.db*"))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, System.Text.Encoding.Latin1);
            Assert.DoesNotContain("s3cr3t-value", await reader.ReadToEndAsync());
        }

        await store.DeleteAsync(reference, CancellationToken.None);
        Assert.Null(await store.GetAsync(reference, CancellationToken.None));
    }
}
