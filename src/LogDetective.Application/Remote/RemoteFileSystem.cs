namespace LogDetective.Application.Remote;

public enum RemoteEntryKind
{
    File = 0,
    Directory = 1,

    /// <summary>A symbolic link whose target does not exist or cannot be read.</summary>
    BrokenLink = 2,

    /// <summary>A device, socket or pipe. Such entries are shown but never opened.</summary>
    Other = 3,
}

/// <param name="Path">Absolute path under which the entry was found.</param>
/// <param name="IsLink">True for a symbolic link; <paramref name="Kind"/> and <paramref name="Size"/> then describe its target.</param>
public sealed record RemoteEntry(string Name, string Path, RemoteEntryKind Kind, long Size, DateTimeOffset ModifiedAt, bool IsLink = false)
{
    public bool IsDirectory => Kind == RemoteEntryKind.Directory;

    public bool IsFile => Kind == RemoteEntryKind.File;
}

/// <summary>
/// A connected server. There is deliberately no way to write, rename, delete or run anything: sources are read-only, and
/// what is not here cannot be called by mistake. Failures are <see cref="RemoteException"/>.
/// </summary>
public interface IRemoteFileSystem : IAsyncDisposable
{
    bool IsConnected { get; }

    /// <summary>Directory the server puts the user in.</summary>
    string HomeDirectory { get; }

    IAsyncEnumerable<RemoteEntry> ListAsync(string directory, CancellationToken cancellationToken);

    /// <summary>Null when nothing exists at the path. Links are followed.</summary>
    Task<RemoteEntry?> FindAsync(string path, CancellationToken cancellationToken);

    /// <summary>The path without symbolic links, as far as the server resolves them. Used to notice loops.</summary>
    Task<string> ResolveAsync(string path, CancellationToken cancellationToken);

    Task<IRemoteFile> OpenAsync(string path, CancellationToken cancellationToken);
}

/// <summary>
/// An open remote file. It stays the file that was opened even when its path is given to another one, which is what makes a
/// rotation detectable without relying on file identifiers that SFTP does not offer.
/// </summary>
public interface IRemoteFile : IAsyncDisposable
{
    /// <summary>Asks the server for the current length.</summary>
    Task<long> GetLengthAsync(CancellationToken cancellationToken);

    /// <summary>Reads at a position. Returns 0 at the end; more can be read later if the file grows.</summary>
    Task<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken);
}

/// <summary>Opens connections. Implementations must refuse a server whose key the user has not confirmed.</summary>
public interface IRemoteGateway
{
    /// <param name="secret">Password or passphrase; null when none is needed or known.</param>
    Task<IRemoteFileSystem> ConnectAsync(RemoteConnectionProfile profile, string? secret, CancellationToken cancellationToken);
}
