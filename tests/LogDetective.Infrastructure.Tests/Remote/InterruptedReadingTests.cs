using System.IO.Compression;
using System.Text;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Queries;
using LogDetective.Application.Remote;
using LogDetective.Application.Sources;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Sftp;

namespace LogDetective.Infrastructure.Tests.Remote;

/// <summary>Reading when the connection, the file or the user do not play along.</summary>
public sealed class InterruptedReadingTests : IAsyncDisposable
{
    private readonly RemoteHost _host = new();

    private TestSftpServer Server => _host.Server;

    private VirtualFiles Files => _host.Server.Files;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private Task<LogSourceConfiguration> FullAsync(string paths, params (string, string)[] more) => _host.SourceAsync(paths, [(SftpSourceSettings.ReadMode, "full"), .. more]);

    [Fact]
    public async Task An_interrupted_read_continues_where_it_stopped()
    {
        Files.Write("/logs/app.log", RemoteHost.Lines(0, 100_000));
        Server.DropAfterBytes = 2_000_000;

        var (entries, partial) = await _host.ReadAsync(await FullAsync("/logs/app.log"));

        Assert.Equal(0, Server.DropAfterBytes); // it was interrupted
        Assert.Equal(100_000, entries.Count);
        Assert.All(entries.Select((e, i) => (e, i)), p => Assert.Equal($"message {p.i}", p.e.Body));
        Assert.Empty(partial);
    }

    [Fact]
    public async Task A_file_that_was_replaced_during_an_interruption_is_not_mixed_with_the_old_one()
    {
        Files.Write("/logs/app.log", RemoteHost.Lines(0, 100_000));
        Server.DropAfterBytes = 2_000_000;
        var configuration = await FullAsync("/logs/app.log");
        var replaced = false;

        var (entries, partial) = (new List<string>(), new List<string>());
        await foreach (var entry in _host.Connector.QueryAsync("remote", configuration, new LogQuery(), partial.Add, default))
        {
            entries.Add(entry.Body);
            if (!replaced && Server.DropAfterBytes == 0)
            {
                replaced = true;
                Files.Write("/logs/app.log", RemoteHost.Lines(0, 100_000, "different"));
            }
        }

        Assert.True(replaced);
        Assert.DoesNotContain(entries, e => e.StartsWith("different"));
        Assert.Contains("replaced", Assert.Single(partial));
    }

    [Fact]
    public async Task A_server_that_stays_away_ends_the_search_with_an_explanation()
    {
        Files.Write("/logs/app.log", RemoteHost.Lines(0, 100_000));
        var profile = await _host.ConnectedProfileAsync(p => p with { Reconnect = new ReconnectSettings { MaxAttempts = 2, FirstDelay = TimeSpan.FromMilliseconds(10), MaxDelay = TimeSpan.FromMilliseconds(10) } });
        var configuration = LogSourceConfiguration.From((SftpSourceSettings.Connection, profile.Id), (SftpSourceSettings.Paths, "/logs/app.log"), (SftpSourceSettings.ReadMode, "full"));

        var count = 0;
        var failure = await Assert.ThrowsAsync<LogSourceException>(async () =>
        {
            await foreach (var _ in _host.Connector.QueryAsync("remote", configuration, new LogQuery(), default))
            {
                if (++count == 1_000)
                {
                    Server.Stop();
                }
            }
        });

        Assert.Equal(SourceErrorCategory.Connection, failure.Category);
        Assert.True(failure.IsRetryable);
        Assert.Contains("given up after 2", failure.Message);
        var activity = _host.Get<RemoteActivityMonitor>().Find("remote")!.Snapshot();
        Assert.Equal((RemoteState.Failed, failure.Message), (activity.State, activity.Error));
    }

    [Fact]
    public async Task A_changed_server_key_is_not_accepted_when_reconnecting()
    {
        Files.Write("/logs/app.log", RemoteHost.Lines(0, 100_000));
        var configuration = await FullAsync("/logs/app.log");
        var count = 0;

        var failure = await Assert.ThrowsAsync<LogSourceException>(async () =>
        {
            await foreach (var _ in _host.Connector.QueryAsync("remote", configuration, new LogQuery(), default))
            {
                if (++count == 1_000)
                {
                    Server.RestartWithNewKey();
                }
            }
        });

        Assert.Equal(SourceErrorCategory.Authentication, failure.Category);
        Assert.Contains("identity", failure.Message);
    }

    [Fact]
    public async Task Reading_can_be_cancelled_and_leaves_nothing_open()
    {
        Files.Write("/logs/app.log", RemoteHost.Lines(0, 200_000));
        var configuration = await FullAsync("/logs/app.log");
        using var cancel = new CancellationTokenSource();
        var count = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in _host.Connector.QueryAsync("remote", configuration, new LogQuery(), cancel.Token))
            {
                if (++count == 100)
                {
                    await cancel.CancelAsync();
                }
            }
        });

        Assert.InRange(count, 100, 50_000);
        await WaitAsync(() => Server.OpenHandles == 0);
    }

    [Fact]
    public async Task A_server_that_stops_answering_is_noticed()
    {
        await using var host = new RemoteHost(o => o.OperationTimeout = TimeSpan.FromMilliseconds(500));
        host.Server.Files.Write("/logs/app.log", RemoteHost.Lines(0, 50_000));
        var configuration = await host.SourceAsync("/logs/app.log", (SftpSourceSettings.ReadMode, "full"));
        var count = 0;
        await foreach (var _ in host.Connector.QueryAsync("remote", configuration, new LogQuery(), default))
        {
            if (++count == 100)
            {
                host.Server.IsSilent = true;
                var later = Task.Delay(1_500).ContinueWith(_ => host.Server.IsSilent = false, TaskScheduler.Default);
            }
        }

        Assert.Equal(50_000, count);
    }

    [Fact]
    public async Task The_bandwidth_limit_holds()
    {
        Files.Write("/logs/app.log", RemoteHost.Lines(0, 20_000)); // about 1 MB
        var configuration = await FullAsync("/logs/app.log", (SftpSourceSettings.BandwidthKilobytes, "512"));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await _host.ReadAsync(configuration);

        Assert.InRange(watch.Elapsed.TotalSeconds, 1.5, 15);
    }

    [Fact]
    public async Task The_cache_saves_transfers_and_notices_a_replaced_file()
    {
        Files.Write("/logs/app.log", RemoteHost.Lines(0, 60_000));
        var configuration = await FullAsync("/logs/app.log", (SftpSourceSettings.UseCache, "true"));
        await _host.ReadAsync(configuration);
        var cache = _host.Get<IRemoteCacheStorage>();
        Assert.InRange(cache.SizeOnDisk, 1_000_000, 10_000_000);

        async Task<(long Bytes, List<string> Bodies)> AgainAsync()
        {
            var (entries, _) = await _host.ReadAsync(configuration);
            return (_host.Get<RemoteActivityMonitor>().Find("remote")!.Snapshot().Bytes, [.. entries.Select(e => e.Body)]);
        }

        Assert.Equal((0, 60_000), (await AgainAsync()) is var same ? (same.Bytes, same.Bodies.Count) : default);

        Files.Append("/logs/app.log", RemoteHost.Lines(60_000, 10));
        var grown = await AgainAsync();
        Assert.Equal(("message 60009", 60_010), (grown.Bodies[^1], grown.Bodies.Count));
        Assert.InRange(grown.Bytes, 1, 300 * 1024);

        Files.Write("/logs/app.log", RemoteHost.Lines(0, 70_000, "different"));
        var other = await AgainAsync();
        Assert.All(other.Bodies, b => Assert.StartsWith("different", b));

        cache.Clear();
        Assert.Equal(0, cache.SizeOnDisk);
        Assert.Equal(70_000, (await AgainAsync()).Bodies.Count);
    }

    [Fact]
    public async Task The_cache_stays_within_its_limit()
    {
        await using var host = new RemoteHost(o => o.MaxCacheBytes = 1024 * 1024);
        for (var i = 0; i < 4; i++)
        {
            host.Server.Files.Write($"/logs/{i}.log", RemoteHost.Lines(0, 12_000));
        }

        var (entries, _) = await host.ReadAsync(await host.SourceAsync("/logs", (SftpSourceSettings.ReadMode, "full"), (SftpSourceSettings.UseCache, "true")));

        Assert.Equal(48_000, entries.Count);
        Assert.InRange(host.Get<IRemoteCacheStorage>().SizeOnDisk, 1, 1024 * 1024);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(20);
        }

        Assert.True(condition());
    }
}
