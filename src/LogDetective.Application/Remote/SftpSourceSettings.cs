using LogDetective.Application.Sources;
using LogDetective.Domain.Sources;

namespace LogDetective.Application.Remote;

/// <summary>
/// Configuration keys of an SSH/SFTP source. Parsing settings (format, encoding, zones…) use the keys of
/// <see cref="FileSourceSettings"/>, because they mean the same for every file.
/// </summary>
public static class SftpSourceSettings
{
    public const string ProviderId = "sftp";

    /// <summary>Id of the connection profile on this computer.</summary>
    public const string Connection = "connection";

    /// <summary>Name of that profile, to say which one is missing when a workspace is opened on another computer.</summary>
    public const string ConnectionName = "connectionName";

    public const string Paths = FileSourceSettings.Paths;
    public const string Depth = "depth";
    public const string MaxFiles = "maxFiles";

    /// <summary>"lines", "bytes" or "full".</summary>
    public const string ReadMode = "readMode";
    public const string LastLines = "lastLines";
    public const string LastMegabytes = "lastMegabytes";
    public const string ChunkKilobytes = "chunkKilobytes";
    public const string BandwidthKilobytes = "bandwidthKilobytes";
    public const string UseCache = "useCache";
    public const string PollMilliseconds = "pollMilliseconds";
    public const string IdlePollMilliseconds = "idlePollMilliseconds";
}

public enum RemoteReadMode
{
    /// <summary>The end of every file. The default, because it costs little whatever the size of the file.</summary>
    LastLines = 0,
    LastBytes = 1,

    /// <summary>Everything. Transfers the complete files.</summary>
    Full = 2,
}

public sealed record RemoteReadOptions
{
    public const int DefaultLastLines = 10_000;
    public const int MaxLastLines = 1_000_000;

    public RemoteReadMode Mode { get; init; }

    public int LastLines { get; init; } = DefaultLastLines;

    public long LastBytes { get; init; } = 10L * 1024 * 1024;

    /// <summary>Bytes asked for at a time. Also the unit in which progress, cancellation and the bandwidth limit act.</summary>
    public int ChunkBytes { get; init; } = 256 * 1024;

    /// <summary>0 means unlimited.</summary>
    public long BytesPerSecond { get; init; }

    public bool UseCache { get; init; }

    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan IdlePoll { get; init; } = TimeSpan.FromSeconds(15);

    public RemoteSearchLimits Limits { get; init; } = new();

    public static RemoteReadOptions From(LogSourceConfiguration configuration) => new()
    {
        Mode = configuration.Get(SftpSourceSettings.ReadMode) switch
        {
            "full" => RemoteReadMode.Full,
            "bytes" => RemoteReadMode.LastBytes,
            _ => RemoteReadMode.LastLines,
        },
        LastLines = Math.Clamp(configuration.GetInt(SftpSourceSettings.LastLines, DefaultLastLines), 1, MaxLastLines),
        LastBytes = Math.Clamp(configuration.GetInt(SftpSourceSettings.LastMegabytes, 10), 1, 100_000) * 1024L * 1024,
        ChunkBytes = Math.Clamp(configuration.GetInt(SftpSourceSettings.ChunkKilobytes, 256), 16, 8 * 1024) * 1024,
        BytesPerSecond = Math.Max(0, configuration.GetInt(SftpSourceSettings.BandwidthKilobytes, 0)) * 1024L,
        UseCache = configuration.GetBool(SftpSourceSettings.UseCache),
        Poll = TimeSpan.FromMilliseconds(Math.Clamp(configuration.GetInt(SftpSourceSettings.PollMilliseconds, 1_000), 100, 600_000)),
        IdlePoll = TimeSpan.FromMilliseconds(Math.Clamp(configuration.GetInt(SftpSourceSettings.IdlePollMilliseconds, 15_000), 100, 3_600_000)),
        Limits = new RemoteSearchLimits(
            Math.Clamp(configuration.GetInt(SftpSourceSettings.Depth, 0), 0, 32), Math.Clamp(configuration.GetInt(SftpSourceSettings.MaxFiles, 200), 1, 10_000)),
    };
}

/// <summary>What reading a selection will transfer, so the user knows it before it starts.</summary>
/// <param name="Bytes">Upper limit of what is transferred.</param>
/// <param name="Selected">Size of all selected files.</param>
/// <param name="CompleteTransfers">Compressed files that have to be transferred completely, even to show only their end.</param>
public sealed record RemoteTransferEstimate(long Bytes, long Selected, IReadOnlyList<RemoteEntry> CompleteTransfers)
{
    /// <summary>A guess for text logs; only used to say roughly how much "the last N lines" is.</summary>
    private const int AssumedLineBytes = 250;

    public bool IsPartial => Bytes < Selected;

    public long CompleteTransferBytes => CompleteTransfers.Sum(f => f.Size);

    public static RemoteTransferEstimate For(IReadOnlyList<RemoteEntry> files, RemoteReadOptions options)
    {
        var complete = files.Where(f => IsGzip(f.Name) || (IsZip(f.Name) && options.Mode != RemoteReadMode.Full)).ToList();
        var bytes = files.Sum(f => complete.Contains(f) || options.Mode == RemoteReadMode.Full ? f.Size
            : Math.Min(f.Size, options.Mode == RemoteReadMode.LastBytes ? options.LastBytes : (long)options.LastLines * AssumedLineBytes));
        return new RemoteTransferEstimate(bytes, files.Sum(f => f.Size), complete);
    }

    public static bool IsGzip(string name) => name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);

    public static bool IsZip(string name) => name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
}
