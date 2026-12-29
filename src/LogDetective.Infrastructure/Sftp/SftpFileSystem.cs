using System.Runtime.CompilerServices;
using LogDetective.Application.Remote;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace LogDetective.Infrastructure.Sftp;

/// <summary>Reads directories and files over one SFTP connection.</summary>
internal sealed class SftpFileSystem(SftpClient client) : IRemoteFileSystem
{
    public bool IsConnected
    {
        get
        {
            try
            {
                return client.IsConnected;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }
    }

    public string HomeDirectory { get; } = RemotePath.Normalize(client.WorkingDirectory);

    public async IAsyncEnumerable<RemoteEntry> ListAsync(string directory, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var entries = client.ListDirectoryAsync(directory, cancellationToken).GetAsyncEnumerator(cancellationToken);
        while (await SftpErrors.RunAsync(async () => await entries.MoveNextAsync(), directory, cancellationToken))
        {
            var entry = entries.Current;
            if (entry.Name is "." or "..")
            {
                continue;
            }

            var path = RemotePath.Combine(directory, entry.Name);
            yield return entry.IsSymbolicLink ? await FollowAsync(entry, path, cancellationToken) : Describe(entry.Name, path, entry.Attributes, isLink: false);
        }
    }

    public async Task<RemoteEntry?> FindAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var found = await SftpErrors.RunAsync(() => client.GetAsync(path, cancellationToken), path, cancellationToken);
            var name = path == RemotePath.Root ? path : RemotePath.Name(path);
            if (!found.IsSymbolicLink)
            {
                return Describe(name, path, found.Attributes, isLink: found.FullName != path);
            }

            // Some servers do not resolve links when asked for the real path. Opening the target tells whether it is a file.
            await using var file = await OpenAsync(path, cancellationToken);
            return new RemoteEntry(name, path, RemoteEntryKind.File, await file.GetLengthAsync(cancellationToken), Utc(found.Attributes.LastWriteTimeUtc), true);
        }
        catch (RemoteException ex) when (ex.Kind == RemoteErrorKind.NotFound)
        {
            return null;
        }
    }

    public async Task<string> ResolveAsync(string path, CancellationToken cancellationToken) =>
        (await SftpErrors.RunAsync(() => client.GetAsync(path, cancellationToken), path, cancellationToken)).FullName;

    public async Task<IRemoteFile> OpenAsync(string path, CancellationToken cancellationToken) =>
        new SftpRemoteFile(await SftpErrors.RunAsync(() => client.OpenAsync(path, FileMode.Open, FileAccess.Read, cancellationToken), path, cancellationToken), path);

    // Closing says goodbye to the server and can take a while, which must not hold up the caller's thread.
    public ValueTask DisposeAsync() => new(Task.Run(client.Dispose));

    private async Task<RemoteEntry> FollowAsync(ISftpFile link, string path, CancellationToken cancellationToken)
    {
        try
        {
            if (await FindAsync(path, cancellationToken) is { } target)
            {
                return target with { IsLink = true };
            }
        }
        catch (RemoteException ex) when (ex.Kind is RemoteErrorKind.PermissionDenied or RemoteErrorKind.Unknown)
        {
            // The target cannot be looked at, which for the user is the same as a link that leads nowhere.
        }

        return new RemoteEntry(link.Name, path, RemoteEntryKind.BrokenLink, 0, Utc(link.LastWriteTimeUtc), true);
    }

    private static RemoteEntry Describe(string name, string path, SftpFileAttributes attributes, bool isLink) => new(name, path,
        attributes.IsDirectory ? RemoteEntryKind.Directory : attributes.IsRegularFile ? RemoteEntryKind.File : RemoteEntryKind.Other,
        attributes.IsDirectory ? 0 : attributes.Size, Utc(attributes.LastWriteTimeUtc), isLink);

    private static DateTimeOffset Utc(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Utc));
}

internal sealed class SftpRemoteFile(SftpFileStream stream, string path) : IRemoteFile
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(3);

    public Task<long> GetLengthAsync(CancellationToken cancellationToken) =>
        SftpErrors.RunAsync(() => Task.Run(() => stream.Length, cancellationToken).WaitAsync(cancellationToken), path, cancellationToken);

    public Task<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken) => SftpErrors.RunAsync(async () =>
    {
        if (stream.Position != offset)
        {
            stream.Seek(offset, SeekOrigin.Begin);
        }

        return await stream.ReadAsync(buffer, cancellationToken);
    }, path, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        try
        {
            // On a connection that no longer answers, saying that the file is closed would wait for the full timeout.
            await stream.DisposeAsync().AsTask().WaitAsync(CloseTimeout);
        }
        catch (Exception ex) when (ex is SshException or ObjectDisposedException or IOException or TimeoutException)
        {
            // The connection is gone, and the server closed the file with it.
        }
    }
}
