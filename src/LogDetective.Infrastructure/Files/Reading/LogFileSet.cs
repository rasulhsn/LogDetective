using System.IO.Compression;
using System.Text.RegularExpressions;

namespace LogDetective.Infrastructure.Files.Reading;

/// <summary>A logical log input: a plain file, a gzip file, or one entry inside a zip archive.</summary>
public sealed record LogInput(string DisplayName, string PhysicalPath, string? ZipEntry, bool IsGzip)
{
    public bool IsTailable => ZipEntry is null && !IsGzip;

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
    public Stream Open()
    {
        var file = new FileStream(PhysicalPath, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite | FileShare.Delete,
            BufferSize = 64 * 1024,
            Options = FileOptions.SequentialScan | FileOptions.Asynchronous,
        });

        if (IsGzip)
        {
            return new GZipStream(file, CompressionMode.Decompress, leaveOpen: false);
        }

        if (ZipEntry is not null)
        {
            var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
            var entry = archive.GetEntry(ZipEntry);
            if (entry is null)
            {
                archive.Dispose();
                throw new FileNotFoundException($"Entry '{ZipEntry}' was not found in '{PhysicalPath}'.");
            }

            return new OwningStream(entry.Open(), archive);
        }

        return file;
    }

    /// <summary>Disposes the owner (zip archive) together with the entry stream.</summary>
    private sealed class OwningStream(Stream inner, IDisposable owner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                owner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>Expands configured paths (files, folders, archives, rotated siblings) into ordered inputs.</summary>
public static partial class LogFileSet
{
    private static readonly HashSet<string> LogExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".log", ".txt", ".json", ".jsonl", ".ndjson", ".csv", ".xml", ".gz", ".zip", ".out", ".err",
    };

    public static IReadOnlyList<LogInput> Resolve(IEnumerable<string> paths, bool includeRotated)
    {
        var inputs = new List<LogInput>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                var files = Directory.EnumerateFiles(path)
                    .Where(IsLogFileName)
                    .Order(StringComparer.OrdinalIgnoreCase);
                foreach (var file in OrderRotationAware(files))
                {
                    AddFile(file, inputs, seen);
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

    public static bool IsLogFileName(string path)
    {
        var name = Path.GetFileName(path);
        return LogExtensions.Contains(Path.GetExtension(name)) || NumberedRotationRegex().IsMatch(name);
    }

    /// <summary>
    /// Returns the rotation set of <paramref name="path"/>, oldest first and the active file last (FR-011):
    /// app.log.3.gz, app.log.2, app.log.1, app-2026-12-03.log, app.log.
    /// </summary>
    public static IReadOnlyList<string> FindRotationSet(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is null || !Directory.Exists(directory))
        {
            return [path];
        }

        var fileName = Path.GetFileName(path);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);

        var numbered = new List<(int Number, string Path)>();
        var dated = new List<(string Key, string Path)>();
        foreach (var candidate in Directory.EnumerateFiles(directory))
        {
            var candidateName = Path.GetFileName(candidate);
            if (string.Equals(candidateName, fileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (candidateName.StartsWith(fileName + ".", StringComparison.OrdinalIgnoreCase))
            {
                var suffix = candidateName[(fileName.Length + 1)..];
                if (suffix.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
                {
                    suffix = suffix[..^3];
                }

                if (int.TryParse(suffix, out var number))
                {
                    numbered.Add((number, candidate));
                }

                continue;
            }

            if (candidateName.StartsWith(stem, StringComparison.OrdinalIgnoreCase) &&
                DatedSuffixRegex().Match(candidateName[stem.Length..]) is { Success: true } match &&
                (extension.Length == 0 || candidateName.Contains(extension, StringComparison.OrdinalIgnoreCase)))
            {
                dated.Add((match.Groups["date"].Value.Replace("-", string.Empty).Replace("_", string.Empty) + candidateName, candidate));
            }
        }

        var result = new List<string>();
        result.AddRange(numbered.OrderByDescending(n => n.Number).Select(n => n.Path));
        result.AddRange(dated.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => d.Path));
        result.Add(path);
        return result;
    }

    private static IEnumerable<string> OrderRotationAware(IEnumerable<string> files)
    {
        // Within a folder, group rotation sets so each set is read oldest-first.
        var list = files.ToList();
        var consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in list.Where(f => !NumberedRotationRegex().IsMatch(Path.GetFileName(f))))
        {
            if (consumed.Contains(file))
            {
                continue;
            }

            foreach (var member in FindRotationSet(file).Where(list.Contains))
            {
                if (consumed.Add(member))
                {
                    yield return member;
                }
            }
        }

        foreach (var file in list.Where(f => !consumed.Contains(f)))
        {
            yield return file;
        }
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
            foreach (var entry in archive.Entries
                         .Where(e => !string.IsNullOrEmpty(e.Name) && e.Length > 0)
                         .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
            {
                inputs.Add(new LogInput($"{Path.GetFileName(file)}!{entry.FullName}", file, entry.FullName, false));
            }

            return;
        }

        var isGzip = extension.Equals(".gz", StringComparison.OrdinalIgnoreCase);
        inputs.Add(new LogInput(Path.GetFileName(file), file, null, isGzip));
    }

    [GeneratedRegex(@"\.\d+(\.gz)?$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedRotationRegex();

    [GeneratedRegex(@"^[-_.](?<date>\d{4}[-_]?\d{2}[-_]?\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex DatedSuffixRegex();
}
