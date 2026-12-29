using System.IO.Compression;
using System.Text;
using LogDetective.Application.Masking;
using LogDetective.Application.Remote;

namespace LogDetective.Infrastructure.Tests.Remote;

public class PreviewTests
{
    private static async Task<RemotePreview> ShowAsync(RemoteHost host, string path)
    {
        var profile = (await host.Connections.GetProfilesAsync(default)).FirstOrDefault() ?? await host.ConnectedProfileAsync();
        await using var lease = await host.Get<RemoteSessionPool>().AcquireAsync(profile.Id, default);
        var entry = await lease.Files.FindAsync(path, default);
        return await host.Get<IRemotePreviewer>().PreviewAsync(lease, entry!, default);
    }

    [Fact]
    public async Task A_large_file_shows_its_end_and_costs_little()
    {
        await using var host = new RemoteHost();
        host.Server.Files.Write("/big.log", RemoteHost.Lines(1, 100_000));
        var preview = await ShowAsync(host, "/big.log");
        Assert.True(preview.IsEnd);
        Assert.Equal(RemoteHost.Line(100_000).TrimEnd('\n'), preview.Text!.TrimEnd('\n').Split('\n')[^1]);
        Assert.Equal(preview.Text.Split('\n')[0], RemoteHost.Line(100_001 - preview.Text.TrimEnd('\n').Split('\n').Length).TrimEnd('\n'));
        Assert.StartsWith("Last 16.0 KB of ", preview.Note);
        Assert.InRange(host.Server.BytesSent, 1, 500_000);
    }

    [Fact]
    public async Task Encodings_archives_and_other_content_are_recognized()
    {
        await using var host = new RemoteHost();
        host.Server.Files.Write("/wide.log", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(RemoteHost.Lines(1, 5_000, "ağ şəbəkə"))]);
        var wide = await ShowAsync(host, "/wide.log");
        Assert.Equal("utf-16", wide.Encoding);
        Assert.Contains("ağ şəbəkə", wide.Text);

        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionMode.Compress, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(RemoteHost.Lines(1, 20_000)));
        }

        host.Server.Files.Write("/old.log.gz", packed.ToArray());
        var old = await ShowAsync(host, "/old.log.gz");
        Assert.StartsWith(RemoteHost.Line(1).TrimEnd('\n'), old.Text);
        Assert.False(old.IsEnd);

        host.Server.Files.Write("/fake.log.gz", "this is not gzip");
        Assert.Null((await ShowAsync(host, "/fake.log.gz")).Text);
        host.Server.Files.Write("/program", [0x7F, 0x45, 0x4C, 0x46, 0, 0, 0, 1, 2, 3, 0, 0, 200, 0, 0, 7]);
        Assert.Null((await ShowAsync(host, "/program")).Text);
        host.Server.Files.Write("/empty.log", string.Empty);
        Assert.Equal("The file is empty.", (await ShowAsync(host, "/empty.log")).Note);
    }

    [Fact]
    public async Task Masking_applies_to_the_preview()
    {
        await using var host = new RemoteHost();
        host.Get<SensitiveDataMasker>().Configure(new MaskingOptions { IsEnabled = true });
        host.Server.Files.Write("/app.log", "2026-12-29 10:00:00 [INFO] login password=hunter2-secret ok\n");
        var preview = await ShowAsync(host, "/app.log");
        Assert.DoesNotContain("hunter2", preview.Text);
        Assert.Contains(SensitiveDataMasker.Mask, preview.Text);
    }
}
