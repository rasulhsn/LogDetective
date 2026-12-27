using System.Text;
using System.Threading.Channels;
using LogDetective.Application.Abstractions;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Files.Reading;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Files.Tail;

/// <summary>
/// Follows one file as lines are appended (FR-014). Polls the file size, so it works on network shares and
/// with writers that keep the file open. Detects truncation (size shrinks) and rotation (the path now points
/// to a different file) and continues from the start of the new content, reporting a notice.
/// </summary>
internal sealed class FileTailer(
    LogInput input,
    int inputIndex,
    string sourceId,
    LogSourceConfiguration configuration,
    TailOptions tailOptions,
    Func<string, int, LogInput, LogSourceConfiguration, ParseContext> createContext,
    ParserFactory parsers,
    FileConnectorOptions options,
    ILogger logger)
{
    private const int ReadChunkBytes = 256 * 1024;
    private static readonly TimeSpan IdentityCheckInterval = TimeSpan.FromSeconds(2);

    private readonly StringBuilder _partialLine = new();
    private long _lineNumber;

    public async Task RunAsync(ChannelWriter<TailEvent> writer, CancellationToken cancellationToken)
    {
        var path = input.PhysicalPath;
        var missingReported = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            if (!File.Exists(path))
            {
                if (!missingReported)
                {
                    await writer.WriteAsync(new TailNotice(sourceId, $"{input.DisplayName} does not exist; waiting for it to appear.", TailNoticeKind.FileMissing), cancellationToken);
                    missingReported = true;
                }

                await Task.Delay(tailOptions.PollInterval, cancellationToken);
                continue;
            }

            missingReported = false;
            var restart = await FollowAsync(writer, cancellationToken, isFirstOpen: _lineNumber == 0);
            if (!restart)
            {
                return;
            }
        }
    }

    /// <summary>Follows the currently opened file. Returns true when the file was rotated and must be reopened.</summary>
    private async Task<bool> FollowAsync(ChannelWriter<TailEvent> writer, CancellationToken cancellationToken, bool isFirstOpen)
    {
        var prepared = await PreparedInput.PrepareAsync(input, configuration, cancellationToken);
        var context = createContext(sourceId, inputIndex, input, configuration);
        var parser = parsers.Create(prepared.Format, configuration.Get(Application.Sources.FileSourceSettings.RecordStartPattern));
        var aggregator = new MultilineAggregator(parser, options.MaxRecordLines, options.MaxRecordChars);
        var decoder = prepared.Encoding.Encoding.GetDecoder();

        await using var stream = new FileStream(input.PhysicalPath, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite | FileShare.Delete,
            Options = FileOptions.Asynchronous,
        });

        var identity = FileIdentity.Of(input.PhysicalPath);
        long position = isFirstOpen && tailOptions.InitialLines > 0
            ? FindStartOfLastLines(stream, tailOptions.InitialLines, prepared.Encoding)
            : isFirstOpen ? stream.Length : 0;
        if (position < prepared.Encoding.PreambleLength)
        {
            position = prepared.Encoding.PreambleLength;
        }

        if (position > prepared.Encoding.PreambleLength)
        {
            parser.ReadHeader(prepared.FirstLines);
        }

        stream.Seek(position, SeekOrigin.Begin);
        _partialLine.Clear();

        var buffer = new byte[ReadChunkBytes];
        var chars = new char[prepared.Encoding.Encoding.GetMaxCharCount(ReadChunkBytes)];
        var idlePolls = 0;
        var lastIdentityCheck = DateTime.UtcNow;

        while (!cancellationToken.IsCancellationRequested)
        {
            var length = stream.Length;
            if (length < position)
            {
                await FlushAsync(aggregator, parser, context, writer, cancellationToken);
                await writer.WriteAsync(new TailNotice(sourceId, $"{input.DisplayName} was truncated; following from the beginning.", TailNoticeKind.Truncated), cancellationToken);
                logger.LogInformation("Tail: file truncated, restarting at offset 0");
                position = 0;
                stream.Seek(0, SeekOrigin.Begin);
                decoder.Reset();
                _partialLine.Clear();
                continue;
            }

            if (length > position)
            {
                idlePolls = 0;
                var read = await stream.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    await Task.Delay(tailOptions.PollInterval, cancellationToken);
                    continue;
                }

                position += read;
                var charCount = decoder.GetChars(buffer, 0, read, chars, 0, flush: false);
                await ProcessCharsAsync(chars.AsMemory(0, charCount), aggregator, parser, context, writer, cancellationToken);
                continue;
            }

            // No new data. A pending multi-line record is emitted once the writer has been quiet for two polls.
            idlePolls++;
            if (idlePolls == 2)
            {
                if (_partialLine.Length > 0)
                {
                    PushLine(_partialLine.ToString(), aggregator, parser, context, out var completed);
                    _partialLine.Clear();
                    if (completed is not null)
                    {
                        await writer.WriteAsync(new TailRecord(completed), cancellationToken);
                    }
                }

                await FlushAsync(aggregator, parser, context, writer, cancellationToken);
            }

            if (DateTime.UtcNow - lastIdentityCheck >= IdentityCheckInterval)
            {
                lastIdentityCheck = DateTime.UtcNow;
                if (!File.Exists(input.PhysicalPath) ||
                    FileIdentity.Of(input.PhysicalPath) != identity ||
                    new FileInfo(input.PhysicalPath).Length < position)
                {
                    await FlushAsync(aggregator, parser, context, writer, cancellationToken);
                    await writer.WriteAsync(new TailNotice(sourceId, $"{input.DisplayName} was rotated; following the new file.", TailNoticeKind.Rotated), cancellationToken);
                    logger.LogInformation("Tail: file rotated, reopening");
                    return true;
                }
            }

            await Task.Delay(tailOptions.PollInterval, cancellationToken);
        }

        return false;
    }

    private async Task ProcessCharsAsync(
        ReadOnlyMemory<char> chunk,
        MultilineAggregator aggregator,
        IRecordParser parser,
        ParseContext context,
        ChannelWriter<TailEvent> writer,
        CancellationToken cancellationToken)
    {
        var start = 0;
        var span = chunk.Span;
        var completedEntries = new List<Domain.Logs.LogEntry>();
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] != '\n')
            {
                continue;
            }

            _partialLine.Append(span[start..i]);
            var line = _partialLine.ToString().TrimEnd('\r');
            _partialLine.Clear();
            start = i + 1;

            PushLine(line, aggregator, parser, context, out var completed);
            if (completed is not null)
            {
                completedEntries.Add(completed);
            }
        }

        _partialLine.Append(span[start..]);

        foreach (var entry in completedEntries)
        {
            await writer.WriteAsync(new TailRecord(entry), cancellationToken);
        }
    }

    private void PushLine(string line, MultilineAggregator aggregator, IRecordParser parser, ParseContext context, out Domain.Logs.LogEntry? entry)
    {
        entry = null;
        _lineNumber++;
        if (aggregator.Push(line, _lineNumber) is { } record)
        {
            entry = parser.Parse(record, context);
        }
    }

    private static async Task FlushAsync(
        MultilineAggregator aggregator,
        IRecordParser parser,
        ParseContext context,
        ChannelWriter<TailEvent> writer,
        CancellationToken cancellationToken)
    {
        if (aggregator.Flush() is { } record && parser.Parse(record, context) is { } entry)
        {
            await writer.WriteAsync(new TailRecord(entry), cancellationToken);
        }
    }

    /// <summary>Finds the offset where the last <paramref name="lines"/> lines start by scanning backwards.</summary>
    internal static long FindStartOfLastLines(Stream stream, int lines, DetectedEncoding encoding)
    {
        var length = stream.Length;
        if (length == 0)
        {
            return 0;
        }

        var unit = encoding.Encoding is UnicodeEncoding ? 2 : 1;
        var newline = encoding.Encoding.GetBytes("\n");
        var block = new byte[64 * 1024];
        var newlines = 0;
        var position = length;

        while (position > 0)
        {
            var size = (int)Math.Min(block.Length, position);
            position -= size;
            stream.Seek(position, SeekOrigin.Begin);
            stream.ReadExactly(block, 0, size);

            for (var i = size - newline.Length; i >= 0; i -= unit)
            {
                if (!block.AsSpan(i, newline.Length).SequenceEqual(newline))
                {
                    continue;
                }

                // The newline that ends the last line does not count.
                if (position + i + newline.Length >= length)
                {
                    continue;
                }

                newlines++;
                if (newlines >= lines)
                {
                    return position + i + newline.Length;
                }
            }
        }

        return 0;
    }

    /// <summary>Identifies the file behind a path, so a rename/recreate rotation can be noticed.</summary>
    private readonly record struct FileIdentity(DateTime CreationTimeUtc)
    {
        public static FileIdentity Of(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return new FileIdentity(info.CreationTimeUtc);
            }
            catch (IOException)
            {
                return default;
            }
        }
    }
}
