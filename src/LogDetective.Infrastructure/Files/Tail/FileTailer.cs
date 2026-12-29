using System.Threading.Channels;
using LogDetective.Application.Abstractions;
using LogDetective.Domain.Logs;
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
        var lines = new TailLines(prepared.Encoding.Encoding, parser, context, options, _lineNumber);

        await using var stream = new FileStream(input.PhysicalPath, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite | FileShare.Delete,
            Options = FileOptions.Asynchronous,
        });

        var identity = FileIdentity.Of(input.PhysicalPath);
        long position = isFirstOpen && tailOptions.InitialLines > 0
            ? await LinePositions.StartOfLastLinesAsync(stream, stream.Length, tailOptions.InitialLines, prepared.Encoding.Encoding, cancellationToken)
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

        var buffer = new byte[ReadChunkBytes];
        var idlePolls = 0;
        var lastIdentityCheck = DateTime.UtcNow;

        while (!cancellationToken.IsCancellationRequested)
        {
            var length = stream.Length;
            if (length < position)
            {
                await WriteAsync(lines.Flush());
                await writer.WriteAsync(new TailNotice(sourceId, $"{input.DisplayName} was truncated; following from the beginning.", TailNoticeKind.Truncated), cancellationToken);
                logger.LogInformation("Tail: file truncated, restarting at offset 0");
                position = 0;
                stream.Seek(0, SeekOrigin.Begin);
                lines.Reset();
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
                await WriteAsync(lines.Add(buffer.AsSpan(0, read)));
                continue;
            }

            // No new data. A pending multi-line record is emitted once the writer has been quiet for two polls.
            idlePolls++;
            if (idlePolls == 2)
            {
                await WriteAsync(lines.Flush());
            }

            if (DateTime.UtcNow - lastIdentityCheck >= IdentityCheckInterval)
            {
                lastIdentityCheck = DateTime.UtcNow;
                if (!File.Exists(input.PhysicalPath) ||
                    FileIdentity.Of(input.PhysicalPath) != identity ||
                    new FileInfo(input.PhysicalPath).Length < position)
                {
                    await WriteAsync(lines.Flush());
                    await writer.WriteAsync(new TailNotice(sourceId, $"{input.DisplayName} was rotated; following the new file.", TailNoticeKind.Rotated), cancellationToken);
                    logger.LogInformation("Tail: file rotated, reopening");
                    return true;
                }
            }

            await Task.Delay(tailOptions.PollInterval, cancellationToken);
        }

        return false;

        async Task WriteAsync(IReadOnlyList<LogEntry> entries)
        {
            _lineNumber = lines.LineNumber;
            foreach (var entry in entries)
            {
                await writer.WriteAsync(new TailRecord(entry), cancellationToken);
            }
        }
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
