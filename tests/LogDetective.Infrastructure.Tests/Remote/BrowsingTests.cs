using LogDetective.Application.Remote;

namespace LogDetective.Infrastructure.Tests.Remote;

public sealed class BrowsingTests : IAsyncDisposable
{
    private readonly RemoteHost _host = new();

    private VirtualFiles Files => _host.Server.Files;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private async Task<IRemoteFileSystem> ConnectAsync() => await _host.Connections.ConnectAsync((await _host.ConnectedProfileAsync()).Id, default);

    private static async Task<List<RemoteEntry>> ListAsync(IRemoteFileSystem files, string directory)
    {
        var entries = new List<RemoteEntry>();
        await foreach (var entry in files.ListAsync(directory, default))
        {
            entries.Add(entry);
        }

        return [.. entries.OrderBy(e => e.Name, StringComparer.Ordinal)];
    }

    [Fact]
    public async Task A_directory_shows_files_directories_and_links()
    {
        Files.Write("/var/log/app.log", "hello").ModifiedAt = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
        Files.Write("/var/log/nginx/access.log", "x");
        Files.Set("/var/log/current", new VirtualFiles.LinkNode("/var/log/app.log"));
        Files.Set("/var/log/web", new VirtualFiles.LinkNode("/var/log/nginx"));
        Files.Set("/var/log/gone", new VirtualFiles.LinkNode("/nowhere"));
        await using var files = await ConnectAsync();

        var entries = await ListAsync(files, "/var/log");

        Assert.Equal(["app.log", "current", "gone", "nginx", "web"], entries.Select(e => e.Name));
        Assert.Equal([RemoteEntryKind.File, RemoteEntryKind.File, RemoteEntryKind.BrokenLink, RemoteEntryKind.Directory, RemoteEntryKind.Directory], entries.Select(e => e.Kind));
        Assert.Equal([false, true, true, false, true], entries.Select(e => e.IsLink));
        Assert.Equal((5, new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero)), (entries[0].Size, entries[0].ModifiedAt));
        Assert.Equal((5, "/var/log/current"), (entries[1].Size, entries[1].Path));
        Assert.Null(await files.FindAsync("/var/log/none.log", default));
    }

    [Fact]
    public async Task A_large_directory_is_listed_completely()
    {
        for (var i = 0; i < 1_234; i++)
        {
            Files.Write($"/logs/f{i:0000}.log", "x");
        }

        await using var files = await ConnectAsync();
        Assert.Equal(1_234, (await ListAsync(files, "/logs")).Count);
    }

    [Fact]
    public async Task Missing_permission_and_missing_paths_are_told_apart()
    {
        Files.Set("/root", new VirtualFiles.DirectoryNode { IsDenied = true });
        Files.Write("/var/secret.log", "x").IsDenied = true;
        await using var files = await ConnectAsync();

        Assert.Equal(RemoteErrorKind.PermissionDenied, (await Assert.ThrowsAsync<RemoteException>(() => ListAsync(files, "/root"))).Kind);
        Assert.Equal(RemoteErrorKind.NotFound, (await Assert.ThrowsAsync<RemoteException>(() => ListAsync(files, "/none"))).Kind);
        Assert.Equal(RemoteErrorKind.PermissionDenied, (await Assert.ThrowsAsync<RemoteException>(() => files.OpenAsync("/var/secret.log", default))).Kind);
        Assert.True(files.IsConnected);
    }

    [Fact]
    public async Task Directories_are_searched_to_a_depth_without_running_in_circles()
    {
        Files.Write("/srv/a.log", "a");
        Files.Write("/srv/readme.md", "not a log");
        Files.Write("/srv/one/b.log", "b");
        Files.Write("/srv/one/two/c.log", "c");
        Files.Set("/srv/one/up", new VirtualFiles.LinkNode("/srv"));
        Files.Set("/srv/self", new VirtualFiles.LinkNode("/srv/self"));
        Files.Set("/srv/closed", new VirtualFiles.DirectoryNode { IsDenied = true });
        await using var files = await ConnectAsync();

        var shallow = await RemoteFileFinder.FindAsync(files, ["/srv"], false, new RemoteSearchLimits(), default);
        var deep = await RemoteFileFinder.FindAsync(files, ["/srv"], false, new RemoteSearchLimits(MaxDepth: 10), default);

        Assert.Equal(["/srv/a.log"], shallow.Files.Select(f => f.Path));
        Assert.Equal(["/srv/a.log", "/srv/one/b.log", "/srv/one/two/c.log"], deep.Files.Select(f => f.Path));
        Assert.Contains("/srv/closed", Assert.Single(deep.Problems));
    }

    [Fact]
    public async Task Limits_are_kept_and_reported()
    {
        for (var i = 0; i < 30; i++)
        {
            Files.Write($"/srv/{i:00}/x.log", "x");
        }

        await using var files = await ConnectAsync();
        var fewFiles = await RemoteFileFinder.FindAsync(files, ["/srv"], false, new RemoteSearchLimits(1, MaxFiles: 10), default);
        var fewDirectories = await RemoteFileFinder.FindAsync(files, ["/srv"], false, new RemoteSearchLimits(1, MaxDirectories: 5), default);

        Assert.Equal(10, fewFiles.Files.Count);
        Assert.Contains("first 10 files", Assert.Single(fewFiles.Problems));
        Assert.Equal(4, fewDirectories.Files.Count);
        Assert.Single(fewDirectories.Problems);
    }

    [Fact]
    public async Task Rotated_files_are_found_oldest_first()
    {
        foreach (var name in new[] { "app.log", "app.log.1", "app.log.2.gz", "app-2026-12-03.log", "app-2026-12-02.log", "other.log", "App.log.7" })
        {
            Files.Write("/logs/" + name, name);
        }

        await using var files = await ConnectAsync();
        var set = await RemoteFileFinder.FindAsync(files, ["/logs/app.log"], includeRotated: true, new RemoteSearchLimits(), default);
        Assert.Equal(["app.log.2.gz", "app.log.1", "app-2026-12-02.log", "app-2026-12-03.log", "app.log"], set.Files.Select(f => f.Name)); // names are case-sensitive on a server
    }

    [Theory]
    [InlineData("/var//log/./app/../x", "/var/log/x")]
    [InlineData("/../..", "/")]
    [InlineData("/a/", "/a")]
    public void Paths_are_normalized(string path, string expected) => Assert.Equal(expected, RemotePath.Normalize(path));

    [Fact]
    public void Paths_have_parents_and_crumbs()
    {
        Assert.Equal("/var", RemotePath.Parent("/var/log"));
        Assert.Equal("/", RemotePath.Parent("/var"));
        Assert.Null(RemotePath.Parent("/"));
        Assert.Equal([("/", "/"), ("var", "/var"), ("log", "/var/log")], RemotePath.Crumbs("/var/log/"));
        Assert.Equal("/etc/x", RemotePath.Combine("/var", "/etc/x"));
        Assert.Equal("a\\b.log", RemotePath.Name("/var/a\\b.log"));
    }
}
