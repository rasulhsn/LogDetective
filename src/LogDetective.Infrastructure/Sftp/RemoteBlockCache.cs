using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LogDetective.Application.Remote;
using LogDetective.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Sftp;

/// <summary>
/// Keeps blocks of remote files on disk, so that searching the same file again does not transfer it again. Log files grow
/// at their end, so blocks stay usable while the file grows; whether it is still the same file is checked by its content.
/// </summary>
public sealed class RemoteBlockCache(string directory, RemoteOptions options, ILogger<RemoteBlockCache> logger) : IRemoteCacheStorage
{
    internal const int BlockBytes = 256 * 1024;
    private const string DescriptionName = "file.json";
    private const string BlockExtension = ".block";
    private readonly Lock _lock = new();
    private long? _size;

    public RemoteBlockCache(AppPaths paths, RemoteOptions options, ILogger<RemoteBlockCache> logger) : this(paths.RemoteCacheDirectory, options, logger)
    {
    }

    public long SizeOnDisk => Blocks().Sum(f => f.Length);

    public void Clear()
    {
        lock (_lock)
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }

            _size = 0;
        }
    }

    /// <summary>The blocks of a file. Blocks of an older file under the same path are deleted. Null when the cache cannot be used.</summary>
    internal async Task<RemoteCachedFile?> OpenAsync(string profileId, string path, long length, DateTimeOffset modifiedAt, IRemoteFile file, CancellationToken cancellationToken)
    {
        // The name of a log file can say something about its content, so it is not used on this computer.
        var folder = Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{profileId}\n{path}")))[..32]);
        try
        {
            var known = ReadDescription(folder);
            if (known is not null && !await IsSameAsync(known, length, modifiedAt, file, cancellationToken))
            {
                Directory.Delete(folder, recursive: true);
                known = null;
                lock (_lock)
                {
                    _size = null;
                }
            }

            Directory.CreateDirectory(folder);
            return new RemoteCachedFile(this, folder, (known ?? new CacheDescription(0, default, 0, 0, string.Empty)) with { Length = length, ModifiedAt = modifiedAt });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The cache for remote files cannot be used");
            return null;
        }
    }

    internal void Store(string file, ReadOnlySpan<byte> bytes)
    {
        lock (_lock)
        {
            var size = _size ??= SizeOnDisk;
            if (size + bytes.Length > options.MaxCacheBytes)
            {
                size = MakeRoom(options.MaxCacheBytes * 4 / 5 - bytes.Length);
            }

            if (size + bytes.Length > options.MaxCacheBytes)
            {
                return;
            }

            // Another source may be reading the block; it then keeps its version and this one is not stored.
            var old = File.Exists(file) ? new FileInfo(file).Length : 0;
            File.WriteAllBytes(file, bytes);
            _size = size - old + bytes.Length;
        }
    }

    private static CacheDescription? ReadDescription(string folder)
    {
        try
        {
            var file = Path.Combine(folder, DescriptionName);
            return File.Exists(file) ? JsonSerializer.Deserialize<CacheDescription>(File.ReadAllBytes(file)) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<bool> IsSameAsync(CacheDescription known, long length, DateTimeOffset modifiedAt, IRemoteFile file, CancellationToken cancellationToken)
    {
        if (known.Length == length && known.ModifiedAt == modifiedAt)
        {
            return true;
        }

        if (known.CheckBytes == 0 || length < known.CheckOffset + known.CheckBytes)
        {
            return false;
        }

        var bytes = new byte[known.CheckBytes];
        return await ContentCheck.ReadFullyAsync(file, known.CheckOffset, bytes, cancellationToken) == bytes.Length &&
               Convert.ToHexString(SHA256.HashData(bytes)) == known.CheckHash;
    }

    /// <summary>Deletes the blocks that were used least recently until at most <paramref name="target"/> bytes are left.</summary>
    private long MakeRoom(long target)
    {
        var blocks = Blocks().OrderBy(f => f.LastWriteTimeUtc).ToList();
        var size = blocks.Sum(f => f.Length);
        foreach (var block in blocks.TakeWhile(_ => size > target))
        {
            size -= block.Length;
            block.Delete();
        }

        return size;
    }

    private IEnumerable<FileInfo> Blocks() =>
        Directory.Exists(directory) ? new DirectoryInfo(directory).EnumerateFiles("*" + BlockExtension, SearchOption.AllDirectories) : [];

    /// <param name="CheckHash">Hash of some bytes near the end of what is stored; a file that still has them there only grew.</param>
    internal sealed record CacheDescription(long Length, DateTimeOffset ModifiedAt, long CheckOffset, int CheckBytes, string CheckHash);

    internal static string BlockPath(string folder, long index) => Path.Combine(folder, index + BlockExtension);

    internal static void WriteDescription(string folder, CacheDescription description) =>
        File.WriteAllBytes(Path.Combine(folder, DescriptionName), JsonSerializer.SerializeToUtf8Bytes(description));
}

/// <summary>The stored blocks of one remote file. Problems with the disk only cost speed, so they are not errors.</summary>
internal sealed class RemoteCachedFile(RemoteBlockCache cache, string folder, RemoteBlockCache.CacheDescription description)
{
    private const int CheckBytes = 1024;
    private RemoteBlockCache.CacheDescription _description = description;

    /// <summary>Null when the block is not stored, or was stored when the file was shorter.</summary>
    public byte[]? TryRead(long index, int expected)
    {
        try
        {
            var file = RemoteBlockCache.BlockPath(folder, index);
            if (!File.Exists(file))
            {
                return null;
            }

            var bytes = File.ReadAllBytes(file);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            return bytes.Length == expected ? bytes : bytes.Length > expected ? bytes[..expected] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Write(long index, byte[] bytes)
    {
        try
        {
            if (bytes.Length == 0)
            {
                return;
            }

            cache.Store(RemoteBlockCache.BlockPath(folder, index), bytes);
            var end = (index * RemoteBlockCache.BlockBytes) + bytes.Length;
            if (end > _description.CheckOffset + _description.CheckBytes)
            {
                var check = bytes.AsSpan(Math.Max(0, bytes.Length - CheckBytes));
                _description = _description with { CheckOffset = end - check.Length, CheckBytes = check.Length, CheckHash = Convert.ToHexString(SHA256.HashData(check)) };
            }

            RemoteBlockCache.WriteDescription(folder, _description);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not stored; the block is transferred again next time.
        }
    }
}
