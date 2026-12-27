using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace LogDetective.Infrastructure.Files.Indexing;

/// <summary>A part of a file that has to be read.</summary>
/// <param name="FirstLine">Number of the line at <paramref name="Start"/>.</param>
/// <param name="KeepFromLine">Records before this line were already delivered and are read again only for the state of the parser.</param>
/// <param name="Header">Lines that put a new parser into the state it had at <paramref name="Start"/>.</param>
internal readonly record struct FileRange(long Start, long End, long FirstLine, long KeepFromLine, IReadOnlyList<string> Header);

/// <summary>
/// The index of one file: a list of blocks with their position, time range, levels and text filter. Entries are only
/// appended, each with its own checksum, so an interrupted write costs the last entry and nothing else. Whatever does not
/// fit (other settings, a replaced or edited file, a damaged entry) makes the index unusable, never the result wrong.
/// </summary>
internal sealed class FileIndex : IDisposable
{
    private const int FormatVersion = 1;
    private const int PreludeBytes = 128;
    private const int ChecksumBytes = 8;
    private const int SampleBytes = 4096;
    private static readonly int MetaBytes = Marshal.SizeOf<BlockMeta>();
    private static readonly int EntryBytes = MetaBytes + BlockFilter.Bytes + ChecksumBytes;

    private readonly string _path;
    private readonly FileStream _file;
    private readonly FileStream _source;
    private readonly bool _canWrite;
    private long _entries;
    private bool _isDamaged;
    private long _headerEntry;

    private FileIndex(string path, FileStream file, FileStream source, bool canWrite) => (_path, _file, _source, _canWrite) = (path, file, source, canWrite);

    /// <summary>Everything before this position is indexed.</summary>
    public long End { get; private set; }

    /// <summary>Number of the line at <see cref="End"/>.</summary>
    public long NextLine { get; private set; } = 1;

    /// <summary>Header lines in effect at <see cref="End"/>.</summary>
    public IReadOnlyList<string> Header { get; private set; } = [];

    public long SizeOnDisk => PreludeBytes + (_entries * EntryBytes);

    /// <summary>False when another reader is already extending the index, or it turned out to be damaged.</summary>
    public bool CanAppend => _canWrite && !_isDamaged;

    /// <summary>Opens the index of a file, or starts a new one. Null when there is none and none can be made now.</summary>
    public static FileIndex? Open(string path, byte[] fingerprint, FileStream source)
    {
        if (OpenFile(path, FileAccess.ReadWrite) is { } writable)
        {
            var index = new FileIndex(path, writable, source, canWrite: true);
            if (index.Load(fingerprint))
            {
                index.WritePrelude(fingerprint);
                return index;
            }

            // A new file instead of an emptied one: somebody may still be reading the old one.
            index.Dispose();
            if (!TryDelete(path) || OpenFile(path, FileAccess.ReadWrite) is not { } created)
            {
                return null;
            }

            index = new FileIndex(path, created, source, canWrite: true);
            index.WritePrelude(fingerprint);
            return index;
        }

        if (OpenFile(path, FileAccess.Read) is { } readable)
        {
            var index = new FileIndex(path, readable, source, canWrite: false);
            if (index.Load(fingerprint))
            {
                return index;
            }

            index.Dispose();
        }

        return null;
    }

    /// <summary>The indexed parts of the file that may contain matches, in order; neighbours are joined.</summary>
    public IEnumerable<FileRange> Select(BlockConditions conditions)
    {
        IReadOnlyList<string> header = [];
        FileRange? open = null;
        FileRange last = new(0, 0, 1, 1, header);
        long lastNextLine = 1;
        var entry = new byte[EntryBytes];
        var count = _entries;
        _file.Position = PreludeBytes;
        for (long i = 0; i < count; i++)
        {
            if (!TryReadEntry(entry, out var meta) || (meta.Kind == BlockMeta.BlockKind && meta.Start != last.End))
            {
                // The positions that follow are unknown. Read everything from here on, starting where the state is known.
                _isDamaged = true;
                End = long.MaxValue;
                yield return open is { } unfinished ? unfinished with { End = long.MaxValue } : last with { End = long.MaxValue, KeepFromLine = lastNextLine };
                yield break;
            }

            if (meta.Kind == BlockMeta.HeaderKind)
            {
                header = HeaderOf(entry, meta);
                continue;
            }

            last = new FileRange(meta.Start, meta.End, meta.FirstLine, meta.FirstLine, header);
            lastNextLine = meta.NextLine;
            if (conditions.MayMatch(meta, entry.AsSpan(MetaBytes, BlockFilter.Bytes)))
            {
                open = open is { } joined ? joined with { End = meta.End } : last;
            }
            else if (open is { } o)
            {
                yield return o;
                open = null;
            }
        }

        if (open is { } rest)
        {
            yield return rest;
        }
    }

    public void Append(BlockBuilder block, long end, long nextLine, IReadOnlyList<string> header)
    {
        var needed = header.SequenceEqual(Header) ? 1 : 2;
        var data = new byte[needed * EntryBytes];
        if (needed == 2)
        {
            // Behind the block, because it applies to the records after it.
            var text = Encoding.UTF8.GetBytes(string.Join('\0', header));
            if (text.Length > BlockFilter.Bytes)
            {
                _isDamaged = true; // no format has such a header; do not index the rest
                return;
            }

            WriteEntry(data.AsSpan(EntryBytes), new BlockMeta { Kind = BlockMeta.HeaderKind, Count = text.Length }, text);
            _headerEntry = _entries + 2;
        }

        WriteEntry(data, block.Complete(end, nextLine) with { TailHash = HashBefore(end), HeaderEntry = _headerEntry }, block.Filter);
        _file.Position = SizeOnDisk;
        _file.Write(data);
        _file.Flush();
        _entries += needed;
        (End, NextLine, Header) = (end, nextLine, header);
    }

    public void Dispose()
    {
        _file.Dispose();
        if (_isDamaged && _canWrite)
        {
            TryDelete(_path);
        }
    }

    public static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // in use; it is tried again another time
        }
    }

    private static FileStream? OpenFile(string path, FileAccess access)
    {
        try
        {
            return new FileStream(path, access == FileAccess.Read ? FileMode.Open : FileMode.OpenOrCreate, access,
                access == FileAccess.Read ? FileShare.ReadWrite | FileShare.Delete : FileShare.Read | FileShare.Delete, 256 * 1024);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Finds the last valid entry and checks that the file still has the content that was indexed.</summary>
    private bool Load(byte[] fingerprint)
    {
        var prelude = new byte[PreludeBytes];
        if (_file.ReadAtLeast(prelude, PreludeBytes, throwOnEndOfStream: false) < PreludeBytes ||
            !prelude.AsSpan(0, 40).SequenceEqual(Prelude(fingerprint).AsSpan(0, 40)) ||
            !prelude.AsSpan(40, 32).SequenceEqual(HashStart()))
        {
            return false;
        }

        var length = BinaryPrimitives.ReadInt64LittleEndian(prelude.AsSpan(72));
        var changed = BinaryPrimitives.ReadInt64LittleEndian(prelude.AsSpan(80));
        if (_source.Length < length || (_source.Length == length && SourceChanged() != changed))
        {
            // Shorter, or changed without growing: not a log file that was appended to.
            return false;
        }

        var entry = new byte[EntryBytes];
        for (_entries = (_file.Length - PreludeBytes) / EntryBytes; _entries > 0; _entries--)
        {
            _file.Position = SizeOnDisk - EntryBytes;
            if (TryReadEntry(entry, out var meta) && meta.Kind == BlockMeta.BlockKind && meta.HeaderEntry <= (_file.Length - PreludeBytes) / EntryBytes && LoadHeader(meta.HeaderEntry))
            {
                (End, NextLine) = (meta.End, meta.NextLine);
                _entries = Math.Max(_entries, meta.HeaderEntry);
                return End <= _source.Length && meta.TailHash == HashBefore(End);
            }
        }

        (Header, _headerEntry) = ([], 0);
        return true;
    }

    private bool LoadHeader(long number)
    {
        _headerEntry = number;
        if (number == 0)
        {
            return true;
        }

        var entry = new byte[EntryBytes];
        _file.Position = PreludeBytes + ((number - 1) * EntryBytes);
        if (!TryReadEntry(entry, out var meta) || meta.Kind != BlockMeta.HeaderKind)
        {
            return false;
        }

        Header = HeaderOf(entry, meta);
        return true;
    }

    private static IReadOnlyList<string> HeaderOf(byte[] entry, in BlockMeta meta) =>
        Encoding.UTF8.GetString(entry, MetaBytes, meta.Count) is { Length: > 0 } text ? text.Split('\0') : [];

    private bool TryReadEntry(byte[] entry, out BlockMeta meta)
    {
        meta = default;
        if (_file.ReadAtLeast(entry, EntryBytes, throwOnEndOfStream: false) < EntryBytes ||
            BinaryPrimitives.ReadInt64LittleEndian(entry.AsSpan(EntryBytes - ChecksumBytes)) != Hash(entry.AsSpan(0, EntryBytes - ChecksumBytes)))
        {
            return false;
        }

        meta = MemoryMarshal.Read<BlockMeta>(entry);
        return true;
    }

    private static void WriteEntry(Span<byte> target, BlockMeta meta, ReadOnlySpan<byte> payload)
    {
        MemoryMarshal.Write(target, meta);
        payload.CopyTo(target[MetaBytes..]);
        BinaryPrimitives.WriteInt64LittleEndian(target[(EntryBytes - ChecksumBytes)..], Hash(target[..(EntryBytes - ChecksumBytes)]));
    }

    private void WritePrelude(byte[] fingerprint)
    {
        var prelude = Prelude(fingerprint);
        HashStart().CopyTo(prelude.AsSpan(40));
        BinaryPrimitives.WriteInt64LittleEndian(prelude.AsSpan(72), _source.Length);
        BinaryPrimitives.WriteInt64LittleEndian(prelude.AsSpan(80), SourceChanged());
        _file.Position = 0;
        _file.Write(prelude);
        _file.Flush();
    }

    private static byte[] Prelude(byte[] fingerprint)
    {
        var prelude = new byte[PreludeBytes];
        "LDIX"u8.CopyTo(prelude);
        BinaryPrimitives.WriteInt32LittleEndian(prelude.AsSpan(4), FormatVersion);
        fingerprint.AsSpan(0, 32).CopyTo(prelude.AsSpan(8));
        return prelude;
    }

    private long SourceChanged() => File.GetLastWriteTimeUtc(_source.SafeFileHandle).Ticks;

    private byte[] HashStart() => SHA256.HashData(ReadSource(0, SampleBytes));

    private long HashBefore(long position) => Hash(ReadSource(Math.Max(0, position - SampleBytes), (int)Math.Min(SampleBytes, position)));

    private byte[] ReadSource(long position, int count)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count && RandomAccess.Read(_source.SafeFileHandle, buffer.AsSpan(read), position + read) is > 0 and var part)
        {
            read += part;
        }

        return buffer[..read];
    }

    private static long Hash(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt64LittleEndian(SHA256.HashData(data));
}
