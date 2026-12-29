namespace LogDetective.Application.Remote;

/// <summary>Limits that protect this computer and the servers. They apply to all remote sources together.</summary>
public sealed class RemoteOptions
{
    /// <summary>How long one request to a connected server may take.</summary>
    public TimeSpan OperationTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Disk space for parts of remote files, when a source uses the cache.</summary>
    public long MaxCacheBytes { get; set; } = 512L * 1024 * 1024;

    /// <summary>Files one source follows at the same time.</summary>
    public int MaxFollowedFiles { get; set; } = 32;

    /// <summary>How often the directories of a source are looked at for new files while it is followed.</summary>
    public TimeSpan NewFileInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long the beginning of a line waits for its end before it is shown as it is.</summary>
    public TimeSpan PartialLineWait { get; set; } = TimeSpan.FromSeconds(5);
}

/// <summary>Parts of remote files kept on this computer. They are copies of log text, so the user can see their size and delete them.</summary>
public interface IRemoteCacheStorage
{
    long SizeOnDisk { get; }

    void Clear();
}
