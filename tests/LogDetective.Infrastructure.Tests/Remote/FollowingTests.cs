using System.Text;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Remote;

namespace LogDetective.Infrastructure.Tests.Remote;

/// <summary>Live view of remote files: every record once, or a visible notice that this is not certain.</summary>
public sealed class FollowingTests : IAsyncDisposable
{
    private const string Log = "/logs/app.log";
    private readonly RemoteHost _host = new();

    private TestSftpServer Server => _host.Server;

    private VirtualFiles Files => _host.Server.Files;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private async Task<LiveView> FollowAsync(int initialLines = 100, string paths = Log) => _host.Follow(await _host.SourceAsync(paths), initialLines);

    private static IEnumerable<string> Messages(int from, int count, string text = "message") => Enumerable.Range(from, count).Select(i => $"{text} {i}");

    [Fact]
    public async Task New_lines_appear_after_the_last_existing_ones()
    {
        Files.Write(Log, RemoteHost.Lines(0, 50_000));
        await using var view = await FollowAsync(10);
        await view.UntilBodyAsync("message 49999");
        for (var i = 50_000; i < 50_020; i++)
        {
            Files.Append(Log, RemoteHost.Line(i));
            await Task.Delay(15);
        }

        await view.UntilBodyAsync("message 50019");

        Assert.Equal(Messages(49_990, 30), view.Bodies);
        Assert.Empty(view.Notices);
        Assert.InRange(Interlocked.Read(ref Server.BytesSent), 1, 1_500_000);
        Assert.Equal(RemoteState.Live, _host.Get<RemoteActivityMonitor>().Find("remote")!.Snapshot().State);
        Assert.Empty(Server.Forbidden);
    }

    [Fact]
    public async Task Following_can_start_at_the_end_or_in_an_empty_or_missing_file()
    {
        Files.Write("/logs/a.log", RemoteHost.Lines(0, 100, "a"));
        Files.Write("/logs/b.log", string.Empty);
        await using var view = await FollowAsync(0, "/logs/a.log|/logs/b.log|/logs/c.log");
        await view.UntilNoticeAsync(TailNoticeKind.FileMissing);
        await Task.Delay(300);
        Files.Append("/logs/a.log", RemoteHost.Line(100, "a"));
        Files.Append("/logs/b.log", RemoteHost.Line(0, "b"));
        Files.Write("/logs/c.log", RemoteHost.Line(0, "c"));

        await view.UntilAsync(v => v.Bodies.Count == 3, "one record of every file");

        Assert.Equal(["a 100", "b 0", "c 0"], view.Bodies.Order());
        Assert.Equal(3, view.Entries.Select(e => e.RecordId).Distinct().Count());
    }

    [Fact]
    public async Task Records_that_arrive_in_pieces_are_put_together()
    {
        var bytes = Encoding.UTF8.GetBytes("2026-12-04 11:00:00.000 +00:00 [ERR] Ödəniş 支付 uğursuz\nSystem.Exception: x\n   at A.B()\n   at C.D()\n" + RemoteHost.Line(1));
        var file = Files.Write(Log, RemoteHost.Line(0));
        await using var view = await FollowAsync();
        await view.UntilBodyAsync("message 0");
        // Pieces of 7 bytes end in the middle of characters and lines.
        foreach (var piece in bytes.Chunk(7))
        {
            file.Append(piece);
            await Task.Delay(4);
        }

        await view.UntilBodyAsync("message 1");

        Assert.Equal(3, view.Entries.Count);
        Assert.Equal("Ödəniş 支付 uğursuz", view.Entries[1].Body.Split('\n')[0]);
        Assert.Contains("C.D()", view.Entries[1].StackTrace);
    }

    [Fact]
    public async Task A_renamed_file_is_read_to_its_end_before_the_new_one()
    {
        Files.Write(Log, RemoteHost.Lines(0, 10));
        await using var view = await FollowAsync();
        await view.UntilBodyAsync("message 9");

        // The writer still has the old file open and writes a last line after the rename.
        Files.Append(Log, RemoteHost.Line(10));
        Files.Move(Log, Log + ".1");
        Files.Append(Log + ".1", RemoteHost.Line(11));
        Files.Write(Log, RemoteHost.Lines(12, 3));

        await view.UntilBodyAsync("message 14");
        Files.Append(Log, RemoteHost.Line(15));
        await view.UntilBodyAsync("message 15");

        Assert.Equal(Messages(0, 16), view.Bodies);
        Assert.Equal([TailNoticeKind.Rotated], view.Notices.Select(n => n.Kind));
    }

    [Fact]
    public async Task A_new_file_that_is_already_longer_than_the_old_one_is_recognized()
    {
        Files.Write(Log, RemoteHost.Lines(0, 5));
        await using var view = await FollowAsync();
        await view.UntilBodyAsync("message 4");
        Files.Move(Log, Log + ".1");
        Files.Write(Log, RemoteHost.Lines(5, 500));

        await view.UntilBodyAsync("message 504");

        Assert.Equal(Messages(0, 505), view.Bodies);
    }

    [Fact]
    public async Task Two_rotations_at_once_lose_nothing()
    {
        Files.Write(Log, RemoteHost.Lines(0, 10));
        await using var view = await FollowAsync();
        await view.UntilBodyAsync("message 9");
        Files.Append(Log, RemoteHost.Line(10));
        Files.Move(Log, Log + ".2");
        Files.Write(Log + ".1", RemoteHost.Lines(11, 20));
        Files.Write(Log, RemoteHost.Lines(31, 4));

        await view.UntilBodyAsync("message 34");

        Assert.Equal(Messages(0, 35), view.Bodies);
    }

    [Fact]
    public async Task A_file_that_was_copied_and_emptied_loses_nothing()
    {
        var file = Files.Write(Log, RemoteHost.Lines(0, 10));
        await using var view = await FollowAsync();
        await view.UntilBodyAsync("message 9");
        file.Append(Encoding.UTF8.GetBytes(RemoteHost.Lines(10, 5)));
        Files.Write(Log + ".1", file.ToArray());
        file.Truncate();
        file.Append(Encoding.UTF8.GetBytes(RemoteHost.Line(15)));

        await view.UntilBodyAsync("message 15");

        Assert.Equal(Messages(0, 16), view.Bodies);
        Assert.Equal([TailNoticeKind.Rotated], view.Notices.Select(n => n.Kind));
    }

    [Fact]
    public async Task An_emptied_file_without_a_copy_is_reported_as_uncertain()
    {
        var file = Files.Write(Log, RemoteHost.Lines(0, 10));
        await using var view = await FollowAsync();
        await view.UntilBodyAsync("message 9");
        file.Truncate();
        file.Append(Encoding.UTF8.GetBytes(RemoteHost.Line(10)));

        await view.UntilBodyAsync("message 10");

        var notice = Assert.Single(view.Notices);
        Assert.Equal(TailNoticeKind.Truncated, notice.Kind);
        Assert.Contains("may be missing", notice.Message);
        Assert.Contains(notice.Message, _host.Get<RemoteActivityMonitor>().Find("remote")!.Snapshot().Warnings);
    }

    [Fact]
    public async Task A_rewritten_file_warns_that_lines_may_repeat()
    {
        var file = Files.Write(Log, RemoteHost.Lines(0, 20));
        await using var view = await FollowAsync();
        await view.UntilBodyAsync("message 19");
        file.Truncate();
        file.Append(Encoding.UTF8.GetBytes(RemoteHost.Lines(0, 10)));

        await view.UntilNoticeAsync(TailNoticeKind.PossibleDuplicate);
        await view.UntilAsync(v => v.Bodies.Count == 30, "the rewritten lines");
    }

    [Fact]
    public async Task A_deleted_file_is_waited_for()
    {
        Files.Write(Log, RemoteHost.Lines(0, 3));
        await using var view = await FollowAsync();
        await view.UntilBodyAsync("message 2");
        Files.Delete(Log);
        await view.UntilNoticeAsync(TailNoticeKind.FileMissing);
        Files.Write(Log, RemoteHost.Lines(3, 2));

        await view.UntilBodyAsync("message 4");

        Assert.Equal(Messages(0, 5), view.Bodies);
    }

    [Fact]
    public async Task An_interruption_loses_and_repeats_nothing()
    {
        Files.Write(Log, RemoteHost.Lines(0, 10));
        await using var view = await FollowAsync();
        await view.UntilBodyAsync("message 9");
        for (var round = 0; round < 3; round++)
        {
            Server.DropConnections();
            Files.Append(Log, RemoteHost.Lines(10 + (round * 5), 5));
            await view.UntilBodyAsync($"message {14 + (round * 5)}");
        }

        Assert.Equal(Messages(0, 25), view.Bodies);
        Assert.Equal(3, view.Notices.Count(n => n.Kind == TailNoticeKind.Reconnected));
        Assert.DoesNotContain(view.Notices, n => n.Kind is TailNoticeKind.Gap or TailNoticeKind.Uncertain or TailNoticeKind.PossibleDuplicate);
    }

    [Fact]
    public async Task A_rotation_during_an_interruption_is_followed_through_the_old_files()
    {
        Files.Write(Log, RemoteHost.Lines(0, 10));
        await using var view = await FollowAsync();
        await view.UntilBodyAsync("message 9");
        Server.Stop();
        Files.Append(Log, RemoteHost.Lines(10, 5));
        Files.Move(Log, Log + ".2");
        Files.Write(Log + ".1", RemoteHost.Lines(15, 5));
        Files.Write(Log, RemoteHost.Lines(20, 5));
        await view.UntilNoticeAsync(TailNoticeKind.Reconnecting);
        Server.Start();

        await view.UntilBodyAsync("message 24");

        Assert.Equal(Messages(0, 25), view.Bodies);
        Assert.Equal([TailNoticeKind.Reconnecting, TailNoticeKind.Reconnected], view.Notices.Select(n => n.Kind));
    }

    [Fact]
    public async Task A_replacement_during_an_interruption_shows_a_gap_when_the_old_file_is_gone()
    {
        Files.Write(Log, RemoteHost.Lines(0, 10));
        await using var view = await FollowAsync();
        await view.UntilBodyAsync("message 9");
        Server.Stop();
        Files.Write(Log, RemoteHost.Lines(100, 40));
        await view.UntilNoticeAsync(TailNoticeKind.Reconnecting);
        Server.Start();

        await view.UntilBodyAsync("message 139");

        Assert.Equal([.. Messages(0, 10), .. Messages(100, 40)], view.Bodies);
        Assert.Contains("may be missing", Assert.Single(view.Notices, n => n.Kind == TailNoticeKind.Gap).Message);
    }

    [Fact]
    public async Task Following_ends_with_an_error_when_the_server_stays_away_or_changes_its_identity()
    {
        Files.Write(Log, RemoteHost.Lines(0, 3));
        await using var view = await FollowAsync();
        await view.UntilBodyAsync("message 2");
        Server.RestartWithNewKey();

        var failure = await Assert.ThrowsAsync<LogSourceException>(() => view.Completion.WaitAsync(TimeSpan.FromSeconds(20)));

        Assert.Equal(SourceErrorCategory.Authentication, failure.Category);
        Assert.Equal(RemoteState.Failed, _host.Get<RemoteActivityMonitor>().Find("remote")!.Snapshot().State);
    }

    [Fact]
    public async Task New_files_of_a_directory_are_followed_and_rotated_ones_are_not_repeated()
    {
        await using var host = new RemoteHost(o => o.NewFileInterval = TimeSpan.FromMilliseconds(300));
        var files = host.Server.Files;
        files.Write("/logs/app.log", RemoteHost.Lines(0, 5));
        await using var view = host.Follow(await host.SourceAsync("/logs"));
        await view.UntilBodyAsync("message 4");
        files.Move("/logs/app.log", "/logs/app.log.1");
        files.Write("/logs/app.log", RemoteHost.Lines(5, 1));
        files.Write("/logs/new.log", RemoteHost.Lines(0, 2, "new"));

        await view.UntilBodyAsync("new 1");
        await view.UntilBodyAsync("message 5");
        await Task.Delay(1_000);

        Assert.Equal([.. Messages(0, 6), "new 0", "new 1"], view.Bodies.Order());
    }

    [Fact]
    public async Task Only_a_limited_number_of_files_is_followed()
    {
        await using var host = new RemoteHost(o => o.MaxFollowedFiles = 3);
        for (var i = 0; i < 6; i++)
        {
            host.Server.Files.Write($"/logs/{i}.log", RemoteHost.Line(i)).ModifiedAt = DateTimeOffset.UtcNow.AddMinutes(-i);
        }

        await using var view = host.Follow(await host.SourceAsync("/logs"));
        await view.UntilAsync(v => v.Bodies.Count == 3, "three records");
        await Task.Delay(300);

        Assert.Equal(["message 0", "message 1", "message 2"], view.Bodies.Order());
        Assert.Contains("newest files", Assert.Single(view.Notices, n => n.Kind == TailNoticeKind.Uncertain).Message);
        Assert.Equal(3, host.Server.OpenHandles);
    }

    [Fact]
    public async Task Stopping_closes_the_files()
    {
        Files.Write(Log, RemoteHost.Lines(0, 3));
        var view = await FollowAsync();
        await view.UntilBodyAsync("message 2");
        Assert.Equal(1, Server.OpenHandles);

        await view.DisposeAsync();

        for (var i = 0; i < 100 && Server.OpenHandles > 0; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(0, Server.OpenHandles);
        Assert.Equal(RemoteState.Disconnected, _host.Get<RemoteActivityMonitor>().Find("remote")!.Snapshot().State);
    }

    [Fact]
    public void Quiet_servers_are_asked_less_often()
    {
        var polling = new AdaptivePolling(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(6));
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(1, polling.Current.TotalSeconds);
            polling.Report(hadData: false);
        }

        Assert.Equal(2, polling.Current.TotalSeconds);
        Enumerable.Range(0, 50).ToList().ForEach(_ => polling.Report(false));
        Assert.Equal(6, polling.Current.TotalSeconds);
        polling.Report(hadData: true);
        Assert.Equal(1, polling.Current.TotalSeconds);
    }

    [Fact]
    public void Pauses_between_attempts_grow_vary_and_end()
    {
        var settings = new ReconnectSettings { MaxAttempts = 8, FirstDelay = TimeSpan.FromSeconds(1), MaxDelay = TimeSpan.FromSeconds(20) };
        var policy = new ReconnectPolicy(settings, new Random(7));

        for (var attempt = 1; attempt <= 8; attempt++)
        {
            var full = Math.Min(20, Math.Pow(2, attempt - 1));
            Assert.InRange(policy.DelayBefore(attempt)!.Value.TotalSeconds, full / 2, full);
        }

        Assert.NotEqual(policy.DelayBefore(8), policy.DelayBefore(8));
        Assert.Null(policy.DelayBefore(9));
    }
}
