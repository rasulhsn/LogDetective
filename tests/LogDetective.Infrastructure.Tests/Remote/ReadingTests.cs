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

public sealed class ReadingTests : IAsyncDisposable
{
    private readonly RemoteHost _host = new();

    private TestSftpServer Server => _host.Server;

    private VirtualFiles Files => _host.Server.Files;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private Task<LogSourceConfiguration> FullAsync(string paths, params (string, string)[] more) => _host.SourceAsync(paths, [(SftpSourceSettings.ReadMode, "full"), .. more]);

    private Task<LogSourceConfiguration> LastLinesAsync(string paths, int lines, params (string, string)[] more) =>
        _host.SourceAsync(paths, [(SftpSourceSettings.LastLines, lines.ToString()), .. more]);

    [Fact]
    public async Task A_complete_read_returns_every_record_and_is_not_partial()
    {
        Files.Write("/logs/app.log", RemoteHost.Lines(0, 5_000));

        var (entries, partial) = await _host.ReadAsync(await FullAsync("/logs/app.log"));

        Assert.Equal(5_000, entries.Count);
        Assert.Equal(("message 0", "message 4999", "app.log:1"), (entries[0].Body, entries[^1].Body, entries[0].OriginalRecordId));
        Assert.Equal("/logs/app.log", entries[0].Resource["log.file.path"]);
        Assert.Empty(partial);
        Assert.Empty(Server.Forbidden);
        var activity = _host.Get<RemoteActivityMonitor>().Find("remote")!.Snapshot();
        Assert.Equal(RemoteState.Disconnected, activity.State);
        Assert.True(activity.Bytes >= Files.Write("/x", RemoteHost.Lines(0, 5_000)).Length);
        Assert.Equal(0, activity.ActiveFiles);
    }

    [Fact]
    public async Task The_end_of_a_large_file_costs_little()
    {
        Files.Write("/logs/big.log", RemoteHost.Lines(0, 400_000)); // about 20 MB

        var (entries, partial) = await _host.ReadAsync(await LastLinesAsync("/logs/big.log", 300));

        Assert.Equal(300, entries.Count);
        Assert.Equal(("message 399700", "message 399999"), (entries[0].Body, entries[^1].Body));
        Assert.StartsWith("big.log@byte ", entries[0].OriginalRecordId);
        Assert.Contains("last 300 lines", Assert.Single(partial));
        Assert.InRange(Interlocked.Read(ref Server.BytesSent), 1, 5 * 1024 * 1024);
    }

    [Fact]
    public async Task Lines_found_by_searching_backwards_are_not_transferred_again()
    {
        var file = Files.Write("/logs/big.log", RemoteHost.Lines(0, 200_000));

        var (entries, _) = await _host.ReadAsync(await LastLinesAsync("/logs/big.log", 150_000));

        Assert.Equal(150_000, entries.Count);
        Assert.Equal("message 50000", entries[0].Body);
        // What the application read, without what the library fetches ahead and drops.
        Assert.InRange(_host.Get<RemoteActivityMonitor>().Find("remote")!.Snapshot().Bytes, 0, file.Length + (128 * 1024));
    }

    [Fact]
    public async Task The_last_megabytes_begin_with_a_complete_record()
    {
        Files.Write("/logs/app.log", RemoteHost.Lines(0, 60_000)); // about 3 MB

        var (entries, partial) = await _host.ReadAsync(await _host.SourceAsync("/logs/app.log", (SftpSourceSettings.ReadMode, "bytes"), (SftpSourceSettings.LastMegabytes, "1")));

        Assert.All(entries, e => Assert.NotNull(e.Timestamp));
        Assert.Equal("message 59999", entries[^1].Body);
        Assert.InRange(entries.Count, 15_000, 30_000);
        Assert.Contains("only the last 1", Assert.Single(partial));
    }

    [Fact]
    public async Task A_partial_read_does_not_begin_inside_a_stack_trace()
    {
        Files.Write("/logs/app.log", RemoteHost.Lines(0, 100) +
            "2026-12-04 11:00:00.000 +00:00 [ERR] failed\nSystem.InvalidOperationException: no\n   at A.B() in a.cs:line 1\n   at C.D() in a.cs:line 2\n" + RemoteHost.Lines(200, 3));

        // Five lines before the end lies the second line of the stack trace.
        var (cut, _) = await _host.ReadAsync(await LastLinesAsync("/logs/app.log", 5));
        var (whole, _) = await _host.ReadAsync(await LastLinesAsync("/logs/app.log", 7));

        Assert.Equal(["message 200", "message 201", "message 202"], cut.Select(e => e.Body));
        Assert.Equal(4, whole.Count);
        Assert.Contains("C.D()", whole[0].StackTrace);
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    public async Task Characters_of_several_bytes_survive_every_chunk_border(string encoding)
    {
        var text = new StringBuilder();
        for (var i = 0; i < 6_000; i++)
        {
            text.Append(RemoteHost.Line(i, "Ödəniş uğursuz oldu 支付失败 🙂"));
        }

        var target = Encoding.GetEncoding(encoding);
        Files.Write("/logs/app.log", (byte[])[.. target.GetPreamble(), .. target.GetBytes(text.ToString())]);

        var (all, _) = await _host.ReadAsync(await FullAsync("/logs/app.log", (SftpSourceSettings.ChunkKilobytes, "16")));
        var (end, _) = await _host.ReadAsync(await LastLinesAsync("/logs/app.log", 4_000, (SftpSourceSettings.ChunkKilobytes, "16")));

        Assert.Equal(6_000, all.Count);
        Assert.All(all.Select((e, i) => (e, i)), p => Assert.Equal($"Ödəniş uğursuz oldu 支付失败 🙂 {p.i}", p.e.Body));
        Assert.Equal(all.Skip(2_000).Select(e => e.Body), end.Select(e => e.Body));
    }

    [Fact]
    public async Task Compressed_files_are_read_and_their_end_is_marked_as_partial()
    {
        using var gzip = new MemoryStream();
        await using (var pack = new GZipStream(gzip, CompressionLevel.Fastest, leaveOpen: true))
        {
            await pack.WriteAsync(Encoding.UTF8.GetBytes(RemoteHost.Lines(0, 1_000)));
        }

        using var zip = new MemoryStream();
        await using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "a.log", "b.log" })
            {
                await using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                await writer.WriteAsync(RemoteHost.Lines(0, 10, name));
            }
        }

        Files.Write("/logs/app.log.1.gz", gzip.ToArray());
        Files.Write("/logs/old.zip", zip.ToArray());

        var (all, none) = await _host.ReadAsync(await FullAsync("/logs/app.log.1.gz|/logs/old.zip"));
        var (end, partial) = await _host.ReadAsync(await LastLinesAsync("/logs/app.log.1.gz", 50));

        Assert.Equal(1_020, all.Count);
        Assert.Empty(none);
        Assert.Equal(["old.zip!a.log", "old.zip!b.log"], all.Skip(1_000).Select(e => (string)e.Resource["log.file.name"]!).Distinct());
        Assert.Equal(("message 950", 50), (end[0].Body, end.Count));
        Assert.Contains("950 earlier record(s)", Assert.Single(partial));
    }

    [Fact]
    public async Task A_damaged_archive_does_not_stop_the_other_files()
    {
        Files.Write("/logs/bad.gz", "this is not gzip");
        Files.Write("/logs/bad.zip", "this is not zip");
        Files.Write("/logs/closed.log", "x").IsDenied = true;
        Files.Write("/logs/good.log", RemoteHost.Lines(0, 3));

        var (entries, partial) = await _host.ReadAsync(await FullAsync("/logs|/logs/missing.log"));

        Assert.Equal(3, entries.Count);
        Assert.Equal(4, partial.Count);
        foreach (var name in new[] { "bad.gz", "bad.zip", "closed.log", "missing.log" })
        {
            Assert.Single(partial, p => p.Contains(name));
        }

        Assert.Equal(0, Server.OpenHandles);
    }

    [Fact]
    public async Task Remote_records_work_with_queries_and_say_that_they_are_partial()
    {
        Files.Write("/logs/app.log", RemoteHost.Lines(0, 1_000) + "2026-12-04 12:00:00.000 +00:00 [ERR] Payment failed\n");
        var source = new LogSource
        {
            Id = "remote", Name = "web server", ProviderId = SftpSourceSettings.ProviderId, Type = LogSourceType.Sftp, Configuration = await LastLinesAsync("/logs/app.log", 100),
        };

        var events = new List<QueryEvent>();
        await foreach (var item in _host.Get<QueryOrchestrator>().ExecuteAsync([source], new LogQuery { SearchText = "failed" }, default))
        {
            events.Add(item);
        }

        Assert.Equal("Payment failed", Assert.Single(events.OfType<EntriesReceived>().SelectMany(e => e.Entries)).Body);
        Assert.Contains("last 100 lines", Assert.Single(Assert.Single(events.OfType<SourceCompleted>()).PartialReasons));
        Assert.True(Assert.IsType<QueryCompleted>(events[^1]).IsPartial);
    }

    [Fact]
    public async Task The_description_of_a_source_shows_what_was_recognized()
    {
        Files.Write("/logs/app.log", """{"Timestamp":"2026-12-04T10:00:00Z","Level":"Error","Message":"x","OrderId":5}""" + "\n");
        var configuration = await FullAsync("/logs/app.log");

        var metadata = await _host.Connector.GetMetadataAsync(configuration, default);
        var test = await _host.Connector.TestConnectionAsync(configuration, default);

        Assert.Equal("jsonl", metadata.Properties["parser"]);
        Assert.Contains(metadata.Fields, f => f.Name.Contains("OrderId"));
        Assert.True(test.Success, test.Message);
        Assert.False((await _host.Connector.TestConnectionAsync(configuration.With(SftpSourceSettings.Paths, "/nothing.log"), default)).Success);
    }

    [Fact]
    public void The_transfer_is_estimated_before_it_starts()
    {
        RemoteEntry File(string name, long size) => new(name, "/" + name, RemoteEntryKind.File, size, default);
        var files = new[] { File("big.log", 5_000_000_000), File("small.log", 1_000), File("old.log.gz", 700_000_000) };

        var end = RemoteTransferEstimate.For(files, new RemoteReadOptions { LastLines = 1_000 });
        var full = RemoteTransferEstimate.For(files, new RemoteReadOptions { Mode = RemoteReadMode.Full });

        Assert.Equal(["old.log.gz"], end.CompleteTransfers.Select(f => f.Name));
        Assert.InRange(end.Bytes, 700_000_000, 701_000_000);
        Assert.True(end.IsPartial);
        Assert.Equal((5_700_001_000, false), (full.Bytes, full.IsPartial));
    }
}
