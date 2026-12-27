using System.Security.Cryptography;
using System.Text;
using LogDetective.Application.Abstractions;
using LogDetective.Infrastructure.Storage;

namespace LogDetective.Infrastructure.Files.Indexing;

/// <summary>
/// The indexes of all files, in one folder with a common size limit. They only save time: each one can be deleted at any
/// moment and is made again while the file is read.
/// </summary>
public sealed class FileIndexStore(string? directory, FileConnectorOptions options) : IIndexStorage
{
    private const string Extension = ".ldx";

    public FileIndexStore(AppPaths paths, FileConnectorOptions options) : this(paths.IndexDirectory, options)
    {
    }

    public long SizeOnDisk => Files().Sum(f => f.Length);

    public int Count => Files().Count();

    public void Clear()
    {
        foreach (var file in Files())
        {
            FileIndex.TryDelete(file.FullName);
        }
    }

    /// <summary>Null when the file is too small for an index, indexing is switched off, or somebody else is making the index.</summary>
    internal FileIndex? Open(FileStream source, string variant, byte[] fingerprint)
    {
        if (directory is null || options.MaxIndexBytes <= 0 || source.Length < options.MinIndexedFileBytes)
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, Name(source.Name, variant));
            var index = FileIndex.Open(path, fingerprint, source);
            if (index is not null)
            {
                File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
            }

            return index;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // an index is optional
        }
    }

    /// <summary>Deletes the indexes that were not used for the longest time. False when there is still not enough room.</summary>
    internal bool MakeRoom(long bytes)
    {
        var files = Files().OrderBy(f => f.LastAccessTimeUtc).ToList();
        var total = files.Sum(f => f.Length);

        // The one that is being written was used last, so it is the only one left when nothing else can be deleted.
        foreach (var file in files.SkipLast(1))
        {
            if (total + bytes <= options.MaxIndexBytes)
            {
                break;
            }

            total -= FileIndex.TryDelete(file.FullName) ? file.Length : 0;
        }

        return total + bytes <= options.MaxIndexBytes;
    }

    private IEnumerable<FileInfo> Files() =>
        directory is not null && Directory.Exists(directory) ? new DirectoryInfo(directory).EnumerateFiles("*" + Extension) : [];

    /// <summary>A hash, because the index folder should not tell which files were opened.</summary>
    private static string Name(string path, string variant) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant() + "\0" + variant)))[..32] + Extension;
}
