using System.IO.Compression;
using LogDetective.Application.Sources;

namespace LogDetective.Infrastructure.Files.Reading;

/// <summary>A logical log input: a plain file, a gzip file, or one entry inside a zip archive.</summary>
public sealed record LogInput(string DisplayName, string PhysicalPath, string? ZipEntry, bool IsGzip)
{
    /// <summary>Opens the file when it is not on this computer. Null reads <see cref="PhysicalPath"/> from the local disk.</summary>
    public Func<CancellationToken, ValueTask<Stream>>? Opener { get; init; }

    /// <summary>True for a file of its own; false for compressed ones, which can only be read from their beginning.</summary>
    public bool IsPlain => ZipEntry is null && !IsGzip;

    /// <summary>True when local features that need a file on this computer, such as indexing, can be used.</summary>
    public bool IsTailable => IsPlain && Opener is null;

    /// <summary>The name used to choose a parser, without compression suffixes.</summary>
    public string LogicalName
    {
        get
        {
            var name = ZipEntry ?? Path.GetFileName(PhysicalPath);
            return IsGzip && name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;
        }
    }

    /// <summary>Opens a read stream that tolerates files being written, rotated or deleted by other processes.</summary>
    public async ValueTask<Stream> OpenAsync(CancellationToken cancellationToken) => Unpack(Opener is null ? OpenLocal() : await Opener(cancellationToken));

    /// <summary>Opens the file on this computer as it is, without unpacking it.</summary>
    public FileStream OpenLocal() => new(PhysicalPath, new FileStreamOptions
    {
        Mode = FileMode.Open,
        Access = FileAccess.Read,
        Share = FileShare.ReadWrite | FileShare.Delete,
        BufferSize = 64 * 1024,
        Options = FileOptions.SequentialScan | FileOptions.Asynchronous,
    });

    private Stream Unpack(Stream file)
    {
        if (IsGzip)
        {
            return new DecompressionGuard(new GZipStream(file, CompressionMode.Decompress, leaveOpen: false), DecompressionLimits.MaxBytes);
        }

        if (ZipEntry is not null)
        {
            try
            {
                var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
                var entry = archive.GetEntry(ZipEntry) ?? throw new FileNotFoundException($"Entry '{ZipEntry}' was not found in '{PhysicalPath}'.");
                return new DecompressionGuard(entry.Open(), DecompressionLimits.MaxBytes, archive);
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        return file;
    }
}

/// <summary>Expands configured paths (files, folders, archives, rotated siblings) into ordered inputs.</summary>
public static class LogFileSet
{
    public static IReadOnlyList<LogInput> Resolve(IEnumerable<string> paths, bool includeRotated)
    {
        var inputs = new List<LogInput>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                foreach (var name in RotatedFiles.Order(Directory.EnumerateFiles(path).Select(f => Path.GetFileName(f)).Where(LogFileNames.IsLog)))
                {
                    AddFile(Path.Combine(path, name), inputs, seen);
                }

                continue;
            }

            var ordered = includeRotated ? FindRotationSet(path) : [path];
            foreach (var file in ordered)
            {
                AddFile(file, inputs, seen);
            }
        }

        return inputs;
    }

    /// <summary>The rotation set of a file, oldest first and the active file last (FR-011).</summary>
    public static IReadOnlyList<string> FindRotationSet(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        return directory is null || !Directory.Exists(directory)
            ? [path]
            : [.. RotatedFiles.SetOf(Path.GetFileName(path), Directory.EnumerateFiles(directory).Select(f => Path.GetFileName(f)))
                .Select(name => name == Path.GetFileName(path) ? path : Path.Combine(directory, name))];
    }

    private static void AddFile(string file, List<LogInput> inputs, HashSet<string> seen)
    {
        if (!seen.Add(Path.GetFullPath(file)))
        {
            return;
        }

        if (!File.Exists(file))
        {
            throw new FileNotFoundException($"The file '{file}' does not exist.", file);
        }

        var extension = Path.GetExtension(file);
        if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(file);
            inputs.AddRange(EntriesOf(archive, file, null));
            return;
        }

        var isGzip = extension.Equals(".gz", StringComparison.OrdinalIgnoreCase);
        inputs.Add(new LogInput(Path.GetFileName(file), file, null, isGzip));
    }

    /// <summary>The logs inside a zip archive.</summary>
    /// <param name="opener">How to open the archive when it is not on this computer.</param>
    public static IEnumerable<LogInput> EntriesOf(ZipArchive archive, string path, Func<CancellationToken, ValueTask<Stream>>? opener)
    {
        if (archive.Entries.Count > DecompressionLimits.MaxArchiveEntries)
        {
            throw new InvalidDataException($"The archive has more than {DecompressionLimits.MaxArchiveEntries} entries.");
        }

        return archive.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name) && e.Length > 0)
            .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .Select(e => new LogInput($"{Path.GetFileName(path)}!{e.FullName}", path, e.FullName, false) { Opener = opener })
            .ToList();
    }
}
