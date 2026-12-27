using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Files.Reading;

namespace LogDetective.Infrastructure.Files.Indexing;

/// <summary>How the records of one file are read. Two readings with the same facts give the same records.</summary>
internal sealed record FileReading(PreparedInput Input, ParseContext Context, Func<IRecordParser> CreateParser, string? RecordStartPattern);

/// <summary>
/// Reads the records of an uncompressed file. Blocks that cannot contain a match according to the index are skipped, and
/// what is not indexed yet is added to the index on the way, so the index grows with the file and needs no extra pass.
/// </summary>
internal sealed class IndexedFileReader(FileIndexStore store, FileConnectorOptions options)
{
    internal const int BlockBytes = 256 * 1024;

    /// <summary>How many blocks are added before the size limit is checked again.</summary>
    private const int BlocksPerCheck = 16;

    /// <param name="hints">Conditions checked later for every record; records that cannot meet them may be left out. Null reads everything.</param>
    public async IAsyncEnumerable<LogEntry> ReadAsync(FileReading reading, LogQuery? hints, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var source = (FileStream)reading.Input.Input.Open();
        using var index = Open(source, reading);
        if (index is not null)
        {
            foreach (var range in index.Select(new BlockConditions(hints)))
            {
                await foreach (var entry in ReadAsync(source, reading, range, null, cancellationToken))
                {
                    yield return entry;
                }
            }

            if (index.End == long.MaxValue)
            {
                yield break;
            }
        }

        var rest = new FileRange(index?.End ?? 0, long.MaxValue, index?.NextLine ?? 1, 0, index?.Header ?? []);
        await foreach (var entry in ReadAsync(source, reading, rest, index is { CanAppend: true } ? index : null, cancellationToken))
        {
            yield return entry;
        }
    }

    /// <summary>Indexes what is not indexed yet and reports the position in the file.</summary>
    /// <returns>False when the file is not indexed, for example because it is too small.</returns>
    public async Task<bool> BuildAsync(FileReading reading, IProgress<long> progress, CancellationToken cancellationToken)
    {
        await using var source = (FileStream)reading.Input.Input.Open();
        using var index = Open(source, reading);
        if (index is not { CanAppend: true })
        {
            return false;
        }

        long count = 0;
        await foreach (var _ in ReadAsync(source, reading, new FileRange(index.End, long.MaxValue, index.NextLine, 0, index.Header), index, cancellationToken))
        {
            if (++count % 4096 == 0)
            {
                progress.Report(index.End);
            }
        }

        return true;
    }

    private FileIndex? Open(FileStream source, FileReading reading)
    {
        var parser = reading.CreateParser();
        return parser.Header is null ? null : store.Open(source, parser.Id, Fingerprint(reading, parser));
    }

    private async IAsyncEnumerable<LogEntry> ReadAsync(
        FileStream source, FileReading reading, FileRange range, FileIndex? target, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        source.Position = range.Start;
        var parser = reading.CreateParser();
        parser.ReadHeader(range.Header);
        var aggregator = new MultilineAggregator(parser, options.MaxRecordLines, options.MaxRecordChars);

        // Not disposed: the stream is used for the next range.
        var reader = new LineReader(source, reading.Input.Encoding.Encoding, options.MaxRecordChars + 1);
        var block = target is null ? null : new BlockBuilder(range.Start, range.FirstLine);
        var blocks = 0;
        for (var number = range.FirstLine; await reader.ReadLineAsync(cancellationToken) is { } line; number++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.LineStart >= range.End)
            {
                break;
            }

            if (aggregator.Push(line, number) is not { } record)
            {
                continue;
            }

            if (parser.Parse(record, reading.Context) is { } entry)
            {
                block?.Add(entry);
                if (record.FirstLineNumber >= range.KeepFromLine)
                {
                    yield return entry;
                }
            }

            // A line without line break may still be growing, and may then turn out not to start a record.
            if (block is not null && reader.IsLineComplete && reader.LineStart - block.Start >= BlockBytes)
            {
                if ((blocks++ % BlocksPerCheck == 0 && !store.MakeRoom(BlocksPerCheck * (BlockFilter.Bytes + 256))) || !TryAppend(target!, block, reader.LineStart, number, parser.Header))
                {
                    block = null;
                    continue;
                }

                block.Restart(reader.LineStart, number);
            }
        }

        if (aggregator.Flush() is { } last && last.FirstLineNumber >= range.KeepFromLine && parser.Parse(last, reading.Context) is { } lastEntry)
        {
            yield return lastEntry;
        }
    }

    private static bool TryAppend(FileIndex index, BlockBuilder block, long end, long nextLine, IReadOnlyList<string>? header)
    {
        try
        {
            if (header is null || !index.CanAppend)
            {
                return false;
            }

            index.Append(block, end, nextLine, header);
            return true;
        }
        catch (IOException)
        {
            return false; // the disk is full, for example; the search itself goes on
        }
    }

    /// <summary>Everything that decides how the text of the file becomes records, including the version of the code that does it.</summary>
    private byte[] Fingerprint(FileReading reading, IRecordParser parser) => SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0',
        parser.Id, parser.Revision,
        parser.GetType().Module.ModuleVersionId, typeof(IndexedFileReader).Module.ModuleVersionId,
        typeof(IRecordParser).Module.ModuleVersionId, typeof(LogEntry).Module.ModuleVersionId,
        reading.Input.Encoding.Name, reading.Input.Format.HeaderMode, reading.RecordStartPattern,
        reading.Context.AssumeUtcForUnzoned, TimeZoneInfo.Local.Id, options.MaxRecordLines, options.MaxRecordChars)));
}
