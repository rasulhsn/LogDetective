using System.Collections.Concurrent;
using System.Threading.Channels;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Remote;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Files;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Files.Reading;
using LogDetective.Infrastructure.Files.Tail;

namespace LogDetective.Infrastructure.Sftp;

/// <summary>What the followers of one source have in common.</summary>
internal sealed record RemoteTailing(
    string SourceId, RemoteReading Reading, LogSourceConfiguration Configuration, ParserFactory Parsers, FileConnectorOptions FileOptions, RemoteOptions Options,
    Func<int, LogInput, ParseContext> CreateContext, ChannelWriter<TailEvent> Writer)
{
    private const int MaxChecks = 1_000;

    /// <summary>What was read last of every file that was followed, to recognize it when it shows up again under a rotated name.</summary>
    public ConcurrentQueue<ContentCheck> Checks { get; } = new();

    public ContentCheck NewCheck()
    {
        var check = new ContentCheck();
        Checks.Enqueue(check);
        if (Checks.Count > MaxChecks)
        {
            Checks.TryDequeue(out _);
        }

        return check;
    }
}

/// <summary>
/// Follows one remote file. It holds the file open and compares it with what its path leads to; if they differ, the old
/// file is read to its end before the new one is begun. After an interruption it continues only where the content proves
/// that it is the same file. When it cannot be sure that nothing was missed or repeated, it says so in the stream.
/// </summary>
internal sealed class RemoteTailer(RemoteTailing tailing, string path, int index)
{
    private const int BeginningBytes = 256;
    private static readonly TimeSpan BusyCheckInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan KeepMissingOpen = TimeSpan.FromMinutes(1);

    private readonly RemoteReading _reading = tailing.Reading;
    private readonly RemoteLink _link = new(tailing.Reading);
    private readonly string _name = RemotePath.Name(path);
    private readonly AdaptivePolling _polling = new(tailing.Reading.Options.Poll, Longer(tailing.Reading.Options.Poll, tailing.Reading.Options.IdlePoll));
    private readonly byte[] _buffer = new byte[Math.Max(PreparedInput.SampleBytes, tailing.Reading.Options.ChunkBytes)];
    private ContentCheck _check = tailing.NewCheck();
    private IRemoteFile? _file;
    private PreparedInput? _prepared;
    private TailLines? _lines;
    private byte[] _beginning = [];
    private long _position;
    private long _lineNumber;
    private DateTimeOffset _modifiedAt;
    private DateTimeOffset _lastRead;
    private DateTimeOffset? _missingSince;
    private int _suspicions;
    private bool _readSinceCheck;

    /// <param name="initialLines">Lines at the end of the file that are shown first; null shows the file from its beginning.</param>
    public async Task RunAsync(int? initialLines, CancellationToken cancellationToken)
    {
        _reading.Activity.FileOpened(path);
        _lastRead = _reading.Time.GetUtcNow();
        try
        {
            var resume = false;
            while (true)
            {
                RemoteException lost;
                try
                {
                    if (resume)
                    {
                        await ResumeAsync(cancellationToken);
                    }
                    else
                    {
                        await StartAsync(initialLines, cancellationToken);
                    }

                    resume = true;
                    _reading.Activity.SetState(RemoteState.Live, path);
                    await FollowAsync(cancellationToken);
                    return;
                }
                catch (RemoteException ex) when (ex.IsTemporary)
                {
                    lost = ex;
                }

                await CloseFileAsync();
                await NoticeAsync(TailNoticeKind.Reconnecting, $"The connection was lost while following {_name}. Trying to connect again.", cancellationToken);
                await _link.ReconnectAsync(lost, cancellationToken);
            }
        }
        catch (RemoteException ex) when (ex.Kind is RemoteErrorKind.PermissionDenied or RemoteErrorKind.NotFound or RemoteErrorKind.Unknown)
        {
            // A problem of this file only. The others of the source are still followed.
            _reading.Activity.Warn($"{path}: {ex.Message}");
            await NoticeAsync(TailNoticeKind.Stopped, $"{_name} is no longer followed: {ex.Message}", cancellationToken);
        }
        finally
        {
            _reading.Activity.FileClosed();
            await CloseFileAsync();
            await _link.DisposeAsync();
        }
    }

    private async Task StartAsync(int? initialLines, CancellationToken cancellationToken)
    {
        (_position, _prepared, _lines, _check) = (0, null, null, tailing.NewCheck());
        if (await FindAsync(cancellationToken) is not { } entry)
        {
            return;
        }

        _file = await OpenAsync(path, cancellationToken);
        _modifiedAt = entry.ModifiedAt;
        var length = await LengthAsync(_file, cancellationToken);
        if (length == 0 || !await PrepareAsync(cancellationToken) || initialLines is null)
        {
            return;
        }

        var encoding = _prepared!.Encoding;
        var start = initialLines == 0 ? length : await StartOfLastLinesAsync(length, initialLines.Value, cancellationToken);
        _position = Math.Max(start, encoding.PreambleLength);
        if (start > encoding.PreambleLength)
        {
            _lines = CreateLines(readHeader: true);
            await RememberBeforeAsync(cancellationToken);
        }
    }

    private async Task<long> StartOfLastLinesAsync(long length, int lines, CancellationToken cancellationToken)
    {
        await using var stream = new OpenFileStream(_link, _file!, length, _reading);
        return await LinePositions.StartOfLastLinesAsync(stream, length, lines, _prepared!.Encoding.Encoding, cancellationToken);
    }

    private async Task FollowAsync(CancellationToken cancellationToken)
    {
        var emptyPolls = 0;
        var quietSince = _reading.Time.GetUtcNow();
        var lastCheck = quietSince;
        while (true)
        {
            var hadData = _file is not null && await ReadToEndAsync(cancellationToken);
            var now = _reading.Time.GetUtcNow();
            _reading.Activity.Refreshed();
            _polling.Report(hadData);
            if (hadData)
            {
                (emptyPolls, quietSince) = (0, now);
            }
            else
            {
                emptyPolls++;
                // A finished record waits for one more empty answer, because its continuation lines may follow. The beginning
                // of a line waits longer: the writer is probably in the middle of it.
                if (_lines is not null && (_lines.HasPartialLine ? now - quietSince >= tailing.Options.PartialLineWait : emptyPolls >= 2))
                {
                    await WriteAsync(_lines.Flush(), cancellationToken);
                }
            }

            if (!hadData || now - lastCheck >= BusyCheckInterval)
            {
                lastCheck = now;
                await CheckPathAsync(cancellationToken);
            }

            await Task.Delay(_polling.Current, _reading.Time, cancellationToken);
        }
    }

    /// <summary>Reads what was appended to the open file.</summary>
    private async Task<bool> ReadToEndAsync(CancellationToken cancellationToken)
    {
        var any = false;
        while (true)
        {
            if (_prepared is null && !await PrepareAsync(cancellationToken))
            {
                return any;
            }

            var position = _position;
            var read = await _link.RunAsync(_ => _file!.ReadAsync(position, _buffer, cancellationToken), cancellationToken);
            if (read == 0)
            {
                return any;
            }

            any = true;
            await AcceptAsync(read, cancellationToken);
        }
    }

    private async Task AcceptAsync(int read, CancellationToken cancellationToken)
    {
        var bytes = _buffer.AsMemory(0, read);
        _position += read;
        _check.Remember(bytes.Span, _position);
        _lastRead = _reading.Time.GetUtcNow();
        _readSinceCheck = true;
        _reading.Activity.Received(read);
        _link.Progress();
        await WriteAsync(_lines!.Add(bytes.Span), cancellationToken);
        await _reading.Limiter.ThrottleAsync(read, cancellationToken);
    }

    /// <summary>Finds out whether the path still leads to the file that is open.</summary>
    private async Task CheckPathAsync(CancellationToken cancellationToken)
    {
        var before = _file is null ? 0 : await LengthAsync(_file, cancellationToken);
        if (await FindAsync(cancellationToken) is not { } entry)
        {
            return;
        }

        if (_file is null)
        {
            // Nothing was open: the file has appeared for the first time, or again after a long absence.
            if (_prepared is not null && !await PathHasSameContentAsync(cancellationToken))
            {
                await ReplaceAsync(truncated: false, entry, cancellationToken);
                return;
            }

            _file = await OpenAsync(path, cancellationToken);
            _modifiedAt = entry.ModifiedAt;
            return;
        }

        var after = await LengthAsync(_file, cancellationToken);
        if (after < _position)
        {
            // The open file itself lost its content, which is what "copy and truncate" does.
            await ReplaceAsync(truncated: true, entry, cancellationToken);
            return;
        }

        // The file can only have grown between the two questions. Any other size at the path belongs to another file, and an
        // equal size may when its time changed although nothing was appended.
        var suspicious = entry.Size < before || entry.Size > after || (entry.ModifiedAt != _modifiedAt && !_readSinceCheck && !_check.IsEmpty);
        (_modifiedAt, _readSinceCheck) = (entry.ModifiedAt, false);
        if (!suspicious || await PathHasSameContentAsync(cancellationToken))
        {
            _suspicions = 0;
            return;
        }

        // Some servers and network file systems answer with an older size for a moment, so one look is not enough.
        if (entry.Size < _position && ++_suspicions < 2)
        {
            return;
        }

        _suspicions = 0;
        await ReplaceAsync(truncated: false, entry, cancellationToken);
    }

    private async Task<bool> PathHasSameContentAsync(CancellationToken cancellationToken)
    {
        if (_check.IsEmpty)
        {
            return false;
        }

        await using var file = await OpenAsync(path, cancellationToken);
        return await _link.RunAsync(_ => _check.MatchesAsync(file, cancellationToken), cancellationToken);
    }

    /// <summary>Goes over to the file that is now at the path, after reading everything that came before it.</summary>
    private async Task ReplaceAsync(bool truncated, RemoteEntry entry, CancellationToken cancellationToken)
    {
        if (_file is not null && !truncated)
        {
            await ReadToEndAsync(cancellationToken);
        }

        var wasOpen = _file is not null;
        var complete = await ReadRotatedAsync(cancellationToken) || (wasOpen && !truncated);
        await CloseFileAsync();
        await WriteAsync(_lines?.Flush() ?? [], cancellationToken);
        if (complete)
        {
            await NoticeAsync(TailNoticeKind.Rotated, $"{_name} was rotated. The old file was read to its end; following the new one.", cancellationToken);
        }
        else if (truncated)
        {
            await UncertainAsync(TailNoticeKind.Truncated,
                $"{_name} was emptied at the server. Lines written after {Time(_lastRead)} and before that may be missing.", cancellationToken);
        }
        else
        {
            await UncertainAsync(TailNoticeKind.Gap, $"{_name} is a new file. Lines written to the old one after {Time(_lastRead)} may be missing.", cancellationToken);
        }

        _modifiedAt = entry.ModifiedAt;
        _file = await OpenAsync(path, cancellationToken);
        await BeginNewFileAsync(cancellationToken);
    }

    /// <summary>Continues after an interruption.</summary>
    private async Task ResumeAsync(CancellationToken cancellationToken)
    {
        if (_check.IsEmpty || _prepared is null)
        {
            // Nothing had been read, so there is nothing that could be missing.
            (_position, _prepared, _lines) = (0, null, null);
            await StartAsync(null, cancellationToken);
            await NoticeAsync(TailNoticeKind.Reconnected, $"Connected again; following {_name}.", cancellationToken);
            return;
        }

        var entry = await FindAsync(cancellationToken);
        if (entry is not null && entry.Size >= _position)
        {
            _file = await OpenAsync(path, cancellationToken);
            if (await _link.RunAsync(_ => _check.MatchesAsync(_file, cancellationToken), cancellationToken))
            {
                _modifiedAt = entry.ModifiedAt;
                await NoticeAsync(TailNoticeKind.Reconnected, $"Connected again. {_name} continues where it stopped; nothing was missed.", cancellationToken);
                return;
            }

            await CloseFileAsync();
        }

        var complete = await ReadRotatedAsync(cancellationToken);
        await WriteAsync(_lines?.Flush() ?? [], cancellationToken);
        if (complete)
        {
            await NoticeAsync(TailNoticeKind.Reconnected, $"Connected again. {_name} was rotated in the meantime; the rest of the old file was read.", cancellationToken);
        }
        else
        {
            await UncertainAsync(TailNoticeKind.Gap,
                $"{_name} was replaced while the connection was lost, and its old content was not found. Lines written after {Time(_lastRead)} may be missing.", cancellationToken);
        }

        if (entry is not null)
        {
            _modifiedAt = entry.ModifiedAt;
            _file = await OpenAsync(path, cancellationToken);
            await BeginNewFileAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Looks for the file that was being followed among its rotated siblings, reads its rest, and then the files that were
    /// written between it and the current one.
    /// </summary>
    /// <returns>True when the old file was found, so that nothing is missing.</returns>
    private async Task<bool> ReadRotatedAsync(CancellationToken cancellationToken)
    {
        if (_check.IsEmpty || RemotePath.Parent(path) is not { } directory)
        {
            return false;
        }

        var siblings = new Dictionary<string, RemoteEntry>(StringComparer.Ordinal);
        try
        {
            await _link.RunAsync(async files =>
            {
                await foreach (var entry in files.ListAsync(directory, cancellationToken))
                {
                    if (entry.IsFile)
                    {
                        siblings[entry.Name] = entry;
                    }
                }

                return true;
            }, cancellationToken);
        }
        catch (RemoteException ex) when (ex.Kind == RemoteErrorKind.PermissionDenied)
        {
            return false;
        }

        // Newest first; the last name of the set is the current file.
        var rotated = RotatedFiles.SetOf(_name, siblings.Keys, StringComparison.Ordinal).SkipLast(1).Reverse().Select(n => siblings[n]).ToList();
        for (var i = 0; i < rotated.Count; i++)
        {
            if (IsCompressed(rotated[i]) || rotated[i].Size < _position)
            {
                continue;
            }

            var old = await OpenAsync(rotated[i].Path, cancellationToken);
            if (!await _link.RunAsync(_ => _check.MatchesAsync(old, cancellationToken), cancellationToken))
            {
                await old.DisposeAsync();
                continue;
            }

            await CloseFileAsync();
            _file = old;
            await ReadToEndAsync(cancellationToken);
            for (var newer = i - 1; newer >= 0; newer--)
            {
                await CloseFileAsync();
                if (IsCompressed(rotated[newer]))
                {
                    await UncertainAsync(TailNoticeKind.Gap, $"{rotated[newer].Name} was written in the meantime and is compressed; its lines are not shown here.", cancellationToken);
                    continue;
                }

                _file = await OpenAsync(rotated[newer].Path, cancellationToken);
                await BeginNewFileAsync(cancellationToken);
                await ReadToEndAsync(cancellationToken);
            }

            return true;
        }

        return false;
    }

    /// <summary>Starts at the beginning of the open file.</summary>
    private async Task BeginNewFileAsync(CancellationToken cancellationToken)
    {
        await WriteAsync(_lines?.Flush() ?? [], cancellationToken);
        var before = _beginning;
        (_position, _prepared, _lines, _beginning, _check) = (0, null, null, [], tailing.NewCheck());
        if (await PrepareAsync(cancellationToken) && before.Length > 0 && _beginning.AsSpan().StartsWith(before))
        {
            await UncertainAsync(TailNoticeKind.PossibleDuplicate, $"The new {_name} begins like the old one. Lines that follow may have been shown before.", cancellationToken);
        }
    }

    /// <summary>Decides format and encoding from the beginning of the open file. False while the file is empty.</summary>
    private async Task<bool> PrepareAsync(CancellationToken cancellationToken)
    {
        var sample = new byte[PreparedInput.SampleBytes];
        var file = _file!;
        var read = await _link.RunAsync(_ => ContentCheck.ReadFullyAsync(file, 0, sample, cancellationToken), cancellationToken);
        if (read == 0)
        {
            return false;
        }

        _prepared = PreparedInput.Decide(Input(), sample.AsSpan(0, read), tailing.Configuration);
        _position = _prepared.Encoding.PreambleLength;
        _lines = CreateLines(readHeader: false);
        _beginning = sample[..Math.Min(read, BeginningBytes)];

        return true;
    }

    private TailLines CreateLines(bool readHeader)
    {
        var parser = tailing.Parsers.Create(_prepared!.Format, tailing.Configuration.Get(FileSourceSettings.RecordStartPattern));
        if (readHeader)
        {
            parser.ReadHeader(_prepared.FirstLines);
        }

        return new TailLines(_prepared.Encoding.Encoding, parser, tailing.CreateContext(index, Input()), tailing.FileOptions, _lineNumber);
    }

    /// <summary>When following starts at the end, the bytes before it are needed to recognize the file later.</summary>
    private async Task RememberBeforeAsync(CancellationToken cancellationToken)
    {
        var bytes = new byte[Math.Min(1024, _position)];
        var read = await _link.RunAsync(_ => ContentCheck.ReadFullyAsync(_file!, _position - bytes.Length, bytes, cancellationToken), cancellationToken);
        if (read == bytes.Length)
        {
            _check.Remember(bytes, _position);
        }
    }

    private LogInput Input() => new(_name, path, null, false);

    private async Task<RemoteEntry?> FindAsync(CancellationToken cancellationToken)
    {
        var entry = await _link.RunAsync(files => files.FindAsync(path, cancellationToken), cancellationToken);
        if (entry is not null)
        {
            _missingSince = null;
            return entry;
        }

        var now = _reading.Time.GetUtcNow();
        if (_missingSince is null)
        {
            _missingSince = now;
            await NoticeAsync(TailNoticeKind.FileMissing, $"{path} does not exist at the moment; waiting for it to appear.", cancellationToken);
        }
        else if (_file is not null && now - _missingSince > KeepMissingOpen)
        {
            // Until now the renamed or deleted file could still be read. Holding it longer would only keep its disk space in use.
            await ReadToEndAsync(cancellationToken);
            await CloseFileAsync();
        }

        return null;
    }

    private Task<IRemoteFile> OpenAsync(string file, CancellationToken cancellationToken) => _link.RunAsync(f => f.OpenAsync(file, cancellationToken), cancellationToken);

    private Task<long> LengthAsync(IRemoteFile file, CancellationToken cancellationToken) => _link.RunAsync(_ => file.GetLengthAsync(cancellationToken), cancellationToken);

    private async Task CloseFileAsync()
    {
        if (Interlocked.Exchange(ref _file, null) is { } file)
        {
            await file.DisposeAsync();
        }
    }

    private async Task WriteAsync(IReadOnlyList<LogEntry> entries, CancellationToken cancellationToken)
    {
        _lineNumber = _lines?.LineNumber ?? _lineNumber;
        foreach (var entry in entries)
        {
            await tailing.Writer.WriteAsync(new TailRecord(entry), cancellationToken);
        }
    }

    private async Task NoticeAsync(TailNoticeKind kind, string message, CancellationToken cancellationToken) =>
        await tailing.Writer.WriteAsync(new TailNotice(tailing.SourceId, message, kind), cancellationToken);

    /// <summary>A notice that also stays visible as a warning of the source.</summary>
    private Task UncertainAsync(TailNoticeKind kind, string message, CancellationToken cancellationToken)
    {
        _reading.Activity.Warn(message);
        return NoticeAsync(kind, message, cancellationToken);
    }

    private string Time(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, _reading.Time.LocalTimeZone).ToString("HH:mm:ss");

    private static bool IsCompressed(RemoteEntry entry) => RemoteTransferEstimate.IsGzip(entry.Name) || RemoteTransferEstimate.IsZip(entry.Name);

    private static TimeSpan Longer(TimeSpan a, TimeSpan b) => a > b ? a : b;

    /// <summary>The open file as a stream, for finding the last lines in it.</summary>
    private sealed class OpenFileStream(RemoteLink link, IRemoteFile file, long length, RemoteReading reading) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get; set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await link.RunAsync(_ => file.ReadAsync(Position, buffer, cancellationToken), cancellationToken);
            Position += read;
            reading.Activity.Received(read);
            await reading.Limiter.ThrottleAsync(read, cancellationToken);
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin == SeekOrigin.Begin ? offset : throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
