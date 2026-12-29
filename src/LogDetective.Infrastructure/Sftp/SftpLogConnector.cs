using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Remote;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Common;
using LogDetective.Infrastructure.Files;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Files.Reading;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Sftp;

/// <summary>
/// Log files on a server, read over SFTP. Formats, encodings, archives and rotated files are handled by the same code as
/// local files; what is added here is everything that a network in between makes necessary.
/// </summary>
public sealed class SftpLogConnector(
    RemoteConnections connections, RemoteSessionPool sessions, RemoteActivityMonitor activities, RemoteBlockCache cache, RemoteOptions options,
    ParserFactory parsers, FileConnectorOptions fileOptions, FileLogConnector files, TimeProvider time, ILogger<SftpLogConnector> logger)
    : ILiveTailConnector, IPartialReadConnector, IConfigurableConnector, IConnectorDiscovery
{
    /// <summary>Lines that may be skipped at the start of a partial read because their record began before it.</summary>
    private const int MaxFragmentLines = 1_000;

    private readonly RecordReader _records = new(parsers, fileOptions);

    public string ProviderId => SftpSourceSettings.ProviderId;

    public string DisplayName => "Remote files (SSH/SFTP)";

    public LogSourceType SourceType => LogSourceType.Sftp;

    public string SecurityNotice =>
        "Files are only read, never changed. Use an account that has no more rights than it needs, and check the fingerprint of the server before you trust it.";

    public LogSourceCapabilities Capabilities { get; } = new()
    {
        SupportsLiveTail = true,
        SupportsFieldDiscovery = true,
        SupportsStableOrdering = true,
        SupportsRegex = true,
        SupportsFullTextSearch = true,
        SupportsSubstringSearch = true,
        SupportsTimeFiltering = true,
        SupportsSeverityFiltering = true,
        IsLocal = true,
    };

    public IReadOnlyList<SettingDescriptor> Settings =>
    [
        new SettingDescriptor
        {
            Key = SftpSourceSettings.Connection, Label = "Connection", Kind = SettingKind.Choice, Required = true, Discoverable = true, Group = "Connection",
            Help = "Connections belong to this computer. A workspace that is opened elsewhere asks for one again.",
        },
        new SettingDescriptor
        {
            Key = SftpSourceSettings.Paths, Label = "Files and directories", Kind = SettingKind.MultiChoice, Required = true, Group = "Files",
            Placeholder = "/var/log/app/app.log", Help = "One path per line, as the server writes it. Directories are expanded to the log files they contain.",
        },
        new SettingDescriptor
        {
            Key = FileSourceSettings.IncludeRotated, Label = "Include rotated files (app.log.1, app.log.2.gz, app-2026-12-04.log)", Kind = SettingKind.Boolean,
            DefaultValue = "false", Group = "Files",
        },
        new SettingDescriptor
        {
            Key = SftpSourceSettings.Depth, Label = "Levels of subdirectories", Kind = SettingKind.Number, DefaultValue = "0", Group = "Files",
            Help = "0 reads only the files directly in a selected directory.",
        },
        new SettingDescriptor { Key = SftpSourceSettings.MaxFiles, Label = "Largest number of files", Kind = SettingKind.Number, DefaultValue = "200", Group = "Files" },
        new SettingDescriptor
        {
            Key = SftpSourceSettings.ReadMode, Label = "Read", Kind = SettingKind.Choice, DefaultValue = "lines", Group = "Reading",
            Options = [new("lines", "The last lines of every file"), new("bytes", "The last megabytes of every file"), new("full", "Complete files")],
            Help = "Reading only the end is quick for files of any size. Complete files are transferred in full for every search.",
        },
        new SettingDescriptor
        {
            Key = SftpSourceSettings.LastLines, Label = "Lines per file", Kind = SettingKind.Number, DefaultValue = RemoteReadOptions.DefaultLastLines.ToString(),
            Group = "Reading", VisibleWhen = $"{SftpSourceSettings.ReadMode}=lines|",
        },
        new SettingDescriptor
        {
            Key = SftpSourceSettings.LastMegabytes, Label = "Megabytes per file", Kind = SettingKind.Number, DefaultValue = "10", Group = "Reading",
            VisibleWhen = $"{SftpSourceSettings.ReadMode}=bytes",
        },
        new SettingDescriptor
        {
            Key = SftpSourceSettings.UseCache, Label = "Keep transferred parts on this computer", Kind = SettingKind.Boolean, DefaultValue = "false", Group = "Reading",
            Help = "Searching again is then much faster. The copies are not encrypted; delete them under Settings.",
        },
        new SettingDescriptor
        {
            Key = SftpSourceSettings.BandwidthKilobytes, Label = "Bandwidth limit (KB per second)", Kind = SettingKind.Number, DefaultValue = "0", Group = "Transfer",
            Help = "0 means no limit.",
        },
        new SettingDescriptor { Key = SftpSourceSettings.ChunkKilobytes, Label = "Chunk size (KB)", Kind = SettingKind.Number, DefaultValue = "256", Group = "Transfer" },
        new SettingDescriptor
        {
            Key = SftpSourceSettings.PollMilliseconds, Label = "Live: ask for new lines every (ms)", Kind = SettingKind.Number, DefaultValue = "1000", Group = "Transfer",
        },
        new SettingDescriptor
        {
            Key = SftpSourceSettings.IdlePollMilliseconds, Label = "Live: slow down when quiet, up to (ms)", Kind = SettingKind.Number, DefaultValue = "15000", Group = "Transfer",
        },
        .. files.Settings.Where(s => s.Group == "Parsing"),
    ];

    public LogSourceConfiguration CreateDefaultConfiguration() =>
        LogSourceConfiguration.From((FileSourceSettings.Parser, "auto"), (SftpSourceSettings.ReadMode, "lines"));

    public IReadOnlyList<string> ValidateConfiguration(LogSourceConfiguration configuration)
    {
        var errors = new List<string>();
        if (configuration.Get(SftpSourceSettings.Connection) is null)
        {
            errors.Add("No connection is chosen.");
        }

        var paths = FileSourceSettings.SplitPaths(configuration.Get(SftpSourceSettings.Paths));
        if (paths.Count == 0)
        {
            errors.Add("No file or directory is chosen.");
        }

        errors.AddRange(paths.Where(p => !p.StartsWith('/')).Select(p => $"'{p}' must be a complete path that begins with '/'."));
        errors.AddRange(files.ValidateParsing(configuration));
        return errors;
    }

    public async Task<IReadOnlyList<SettingOption>> DiscoverAsync(string settingKey, LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        settingKey == SftpSourceSettings.Connection
            ? [.. (await connections.GetProfilesAsync(cancellationToken)).Select(p => new SettingOption(p.Id, p.Name, p.Address))]
            : [];

    public Task<IReadOnlyList<DiscoveredColumn>> DiscoverColumnsAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DiscoveredColumn>>([]);

    public async Task<ConnectionTestResult> TestConnectionAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        if (ValidateConfiguration(configuration) is { Count: > 0 } errors)
        {
            return ConnectionTestResult.Failed(string.Join(" ", errors), stopwatch.Elapsed);
        }

        try
        {
            var read = RemoteReadOptions.From(configuration);
            await using var lease = await sessions.AcquireAsync(ProfileId(configuration), cancellationToken);
            var found = await SelectAsync(lease, configuration, read, cancellationToken);
            foreach (var file in found.Files.Take(20))
            {
                await using var opened = await lease.RunAsync(f => f.OpenAsync(file.Path, cancellationToken), cancellationToken);
            }

            var estimate = RemoteTransferEstimate.For(found.Files, read);
            var message = $"Connected. {found.Files.Count:N0} file(s), {ByteText.Format(estimate.Selected)}; a search transfers about {ByteText.Format(estimate.Bytes)}.";
            return found.Files.Count == 0
                ? ConnectionTestResult.Failed("Connected, but there is no file to read. " + string.Join(" ", found.Problems), stopwatch.Elapsed)
                : ConnectionTestResult.Ok(string.Join(" ", [message, .. found.Problems.Take(5)]), stopwatch.Elapsed);
        }
        catch (RemoteException ex)
        {
            return ConnectionTestResult.Failed(ex.Message, stopwatch.Elapsed);
        }
    }

    public async Task<LogSourceMetadata> GetMetadataAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        // The beginning of the first file is enough to see the format; it is a separate, small read.
        var reading = await StartReadingAsync("metadata", configuration, cancellationToken);
        try
        {
            RemoteFileSelection found;
            await using (var lease = await sessions.AcquireAsync(reading.ProfileId, cancellationToken))
            {
                found = await SelectAsync(lease, configuration, reading.Options, cancellationToken);
            }

            var properties = new Dictionary<string, string> { ["inputs"] = found.Files.Count.ToString() };
            var fields = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            if (found.Files.FirstOrDefault(f => !RemoteTransferEstimate.IsZip(f.Name)) is { } first)
            {
                var prepared = await PreparedInput.PrepareAsync(Input(first, reading), configuration, cancellationToken);
                properties["parser"] = prepared.IsJsonArray ? "json" : prepared.Format.ParserId;
                properties["parserExplanation"] = prepared.Format.Explanation;
                properties["encoding"] = prepared.Encoding.Name;
                var count = 0;
                await foreach (var entry in _records.ReadAsync(prepared, CreateContext("metadata", 0, prepared.Input, configuration, null), configuration, cancellationToken))
                {
                    fields.UnionWith(entry.Attributes.Keys);
                    if (++count >= 200)
                    {
                        break;
                    }
                }
            }

            return new LogSourceMetadata
            {
                Description = string.Join(Environment.NewLine, found.Files.Select(f => f.Path).Concat(found.Problems)),
                Fields = [.. fields.Select(f => new SourceField(f))],
                Properties = properties,
            };
        }
        catch (RemoteException ex)
        {
            throw ex.ToSourceException();
        }
    }

    public IAsyncEnumerable<LogEntry> QueryAsync(string sourceId, LogSourceConfiguration configuration, LogQuery query, CancellationToken cancellationToken) =>
        QueryAsync(sourceId, configuration, query, _ => { }, cancellationToken);

    public async IAsyncEnumerable<LogEntry> QueryAsync(
        string sourceId, LogSourceConfiguration configuration, LogQuery query, Action<string> reportPartial, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var activity = activities.For(sourceId);
        await using var records = ReadAllAsync(sourceId, configuration, Partial, cancellationToken).GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                try
                {
                    if (!await records.MoveNextAsync())
                    {
                        break;
                    }
                }
                catch (RemoteException ex)
                {
                    activity.Failed(ex.Message);
                    throw ex.ToSourceException();
                }

                yield return records.Current;
            }
        }
        finally
        {
            activity.Finished();
        }

        void Partial(string reason)
        {
            activity.Warn(reason);
            reportPartial(reason);
        }
    }

    public async IAsyncEnumerable<TailEvent> TailAsync(
        string sourceId, LogSourceConfiguration configuration, TailOptions tailOptions, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var activity = activities.For(sourceId);
        await using var events = FollowAllAsync(sourceId, configuration, tailOptions, cancellationToken).GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                try
                {
                    if (!await events.MoveNextAsync())
                    {
                        break;
                    }
                }
                catch (RemoteException ex)
                {
                    activity.Failed(ex.Message);
                    throw ex.ToSourceException();
                }

                yield return events.Current;
            }
        }
        finally
        {
            activity.Finished();
        }
    }

    private async IAsyncEnumerable<LogEntry> ReadAllAsync(
        string sourceId, LogSourceConfiguration configuration, Action<string> partial, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var reading = await StartReadingAsync(sourceId, configuration, cancellationToken);

        // Held until the end, so the connection is not closed and opened again between two files.
        await using var lease = await sessions.AcquireAsync(reading.ProfileId, cancellationToken);
        reading.Activity.SetState(RemoteState.Connected);
        var found = await SelectAsync(lease, configuration, reading.Options, cancellationToken);
        found.Problems.ToList().ForEach(partial);
        if (found.Files.Count == 0)
        {
            throw new RemoteException(RemoteErrorKind.NotFound, "There is no file to read. " + string.Join(" ", found.Problems));
        }

        reading.Activity.Expect(RemoteTransferEstimate.For(found.Files, reading.Options).Bytes);
        var failed = 0;
        var index = 0;
        foreach (var file in found.Files)
        {
            reading.Activity.SetState(RemoteState.Reading, file.Path);
            IReadOnlyList<LogInput> inputs;
            try
            {
                inputs = await InputsAsync(file, reading, cancellationToken);
            }
            catch (Exception ex) when (IsProblemOfOneFile(ex))
            {
                failed++;
                partial($"{file.Path} was not read: {ex.Message}");
                continue;
            }

            foreach (var input in inputs)
            {
                await using var records = ReadInputAsync(input, sourceId, index++, reading, configuration, partial, cancellationToken).GetAsyncEnumerator(cancellationToken);
                while (true)
                {
                    try
                    {
                        if (!await records.MoveNextAsync())
                        {
                            break;
                        }
                    }
                    catch (Exception ex) when (IsProblemOfOneFile(ex))
                    {
                        failed++;
                        partial($"{input.DisplayName} was not read completely: {ex.Message}");
                        break;
                    }

                    yield return records.Current;
                }
            }
        }

        logger.LogInformation("Read {Count} remote file(s), {Failed} with problems", found.Files.Count, failed);
    }

    private static bool IsProblemOfOneFile(Exception exception) =>
        exception is InvalidDataException or RemoteException { Kind: RemoteErrorKind.PermissionDenied or RemoteErrorKind.NotFound or RemoteErrorKind.FileChanged or RemoteErrorKind.Unknown };

    private async IAsyncEnumerable<LogEntry> ReadInputAsync(LogInput input, string sourceId, int index, RemoteReading reading, LogSourceConfiguration configuration,
        Action<string> partial, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var prepared = await PreparedInput.PrepareAsync(input, configuration, cancellationToken);
        if (reading.Options.Mode == RemoteReadMode.Full)
        {
            await foreach (var entry in _records.ReadAsync(prepared, CreateContext(sourceId, index, input, configuration, null), configuration, cancellationToken))
            {
                yield return entry;
            }

            yield break;
        }

        if (!input.IsPlain || prepared.IsJsonArray)
        {
            // Neither a compressed file nor a JSON array can be entered in the middle, so all of it passes and the end is kept.
            var kept = new RecordWindow(reading.Options);
            await foreach (var entry in _records.ReadAsync(prepared, CreateContext(sourceId, index, input, configuration, null), configuration, cancellationToken))
            {
                kept.Add(entry);
            }

            if (kept.Dropped > 0)
            {
                partial($"{input.DisplayName}: only the end was used; {kept.Dropped:N0} earlier record(s) were left out.");
            }

            foreach (var entry in kept.Entries)
            {
                yield return entry;
            }

            yield break;
        }

        await using var stream = (RemoteFileStream)await input.OpenAsync(cancellationToken);
        var start = await FindStartAsync(stream, prepared.Encoding, reading.Options, cancellationToken);
        var parser = parsers.Create(prepared.Format, configuration.Get(FileSourceSettings.RecordStartPattern));
        if (start > prepared.Encoding.PreambleLength)
        {
            partial(reading.Options.Mode == RemoteReadMode.LastBytes
                ? $"{input.DisplayName}: only the last {ByteText.Format(stream.Length - start)} of {ByteText.Format(stream.Length)} were read."
                : $"{input.DisplayName}: only the last {reading.Options.LastLines:N0} lines ({ByteText.Format(stream.Length - start)} of {ByteText.Format(stream.Length)}) were read.");
            parser.ReadHeader(prepared.FirstLines);
            start = await SkipFragmentAsync(stream, start, parser, prepared.Encoding.Encoding, cancellationToken);
        }

        stream.Position = start;
        stream.KeepChunks = false;
        using var reader = new LineReader(stream, prepared.Encoding.Encoding, fileOptions.MaxRecordChars + 1);
        await foreach (var entry in _records.ReadLinesAsync(reader, parser, CreateContext(sourceId, index, input, configuration, "@byte "), r => r.LineStart, cancellationToken))
        {
            yield return entry;
        }
    }

    private static async Task<long> FindStartAsync(RemoteFileStream stream, DetectedEncoding encoding, RemoteReadOptions options, CancellationToken cancellationToken)
    {
        stream.KeepChunks = true;
        return options.Mode == RemoteReadMode.LastBytes
            ? await LinePositions.NextLineStartAsync(stream, stream.Length - options.LastBytes, stream.Length, encoding.Encoding, cancellationToken)
            : await LinePositions.StartOfLastLinesAsync(stream, stream.Length, options.LastLines, encoding.Encoding, cancellationToken);
    }

    /// <summary>
    /// A partial read can begin inside a record, for example between the lines of a stack trace. That piece is skipped, because
    /// it would look like a record of its own.
    /// </summary>
    private async Task<long> SkipFragmentAsync(RemoteFileStream stream, long start, IRecordParser parser, Encoding encoding, CancellationToken cancellationToken)
    {
        stream.Position = start;
        var reader = new LineReader(new Unowned(stream), encoding, fileOptions.MaxRecordChars + 1);
        for (var skipped = 0; skipped < MaxFragmentLines && await reader.ReadLineAsync(cancellationToken) is { } line; skipped++)
        {
            if (parser.IsRecordStart(line))
            {
                return reader.LineStart;
            }
        }

        return start;
    }

    private async IAsyncEnumerable<TailEvent> FollowAllAsync(
        string sourceId, LogSourceConfiguration configuration, TailOptions tailOptions, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var reading = await StartReadingAsync(sourceId, configuration, cancellationToken);
        await using var lease = await sessions.AcquireAsync(reading.ProfileId, cancellationToken);
        reading.Activity.SetState(RemoteState.Connected);
        var paths = FileSourceSettings.SplitPaths(configuration.Get(SftpSourceSettings.Paths)).Select(RemotePath.Normalize).ToList();
        await foreach (var item in TailStreams.MergeAsync([(writer, stop) => FollowAsync(writer, stop)], cancellationToken))
        {
            yield return item;
        }

        async Task FollowAsync(ChannelWriter<TailEvent> writer, CancellationToken stop)
        {
            var tailing = new RemoteTailing(sourceId, reading, configuration, parsers, fileOptions, options,
                (index, input) => CreateContext(sourceId, index, input, configuration, " live line "), writer);
            await using var followers = new RemoteFollowers(tailing, paths, tailOptions);
            await followers.RunAsync(stop);
        }
    }

    private async Task<RemoteReading> StartReadingAsync(string sourceId, LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var read = RemoteReadOptions.From(configuration);
        var profileId = ProfileId(configuration);
        var profile = await connections.GetProfileAsync(profileId, cancellationToken) ?? throw new RemoteException(RemoteErrorKind.Configuration,
            $"The connection '{configuration.Get(SftpSourceSettings.ConnectionName) ?? "of this source"}' does not exist on this computer. Edit the source and choose one.").ToSourceException();
        var activity = activities.For(sourceId);
        activity.Begin($"{profile.Name} ({profile.Address})");
        return new RemoteReading(profileId, sessions, new ReconnectPolicy(profile.Reconnect, Random.Shared), read, activity, new BandwidthLimiter(read.BytesPerSecond, time), time)
        {
            Cache = read.UseCache ? cache : null,
        };
    }

    private static string ProfileId(LogSourceConfiguration configuration) => configuration.Get(SftpSourceSettings.Connection) ?? string.Empty;

    private static Task<RemoteFileSelection> SelectAsync(RemoteLease lease, LogSourceConfiguration configuration, RemoteReadOptions options, CancellationToken cancellationToken) =>
        RemoteFileFinder.FindAsync(lease.Files, FileSourceSettings.SplitPaths(configuration.Get(SftpSourceSettings.Paths)),
            configuration.GetBool(FileSourceSettings.IncludeRotated), options.Limits, cancellationToken);

    private static LogInput Input(RemoteEntry file, RemoteReading reading) => new(file.Name, file.Path, null, RemoteTransferEstimate.IsGzip(file.Name))
    {
        Opener = async cancellationToken => await RemoteFileStream.OpenAsync(reading, file, cancellationToken),
    };

    /// <summary>The logs of one remote file: itself, or the entries of a zip archive. Only the directory of an archive is read for this.</summary>
    private static async Task<IReadOnlyList<LogInput>> InputsAsync(RemoteEntry file, RemoteReading reading, CancellationToken cancellationToken)
    {
        var input = Input(file, reading);
        if (!RemoteTransferEstimate.IsZip(file.Name))
        {
            return [input];
        }

        await using var stream = await input.OpenAsync(cancellationToken);
        return await Task.Run<IReadOnlyList<LogInput>>(() =>
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            return [.. LogFileSet.EntriesOf(archive, file.Path, input.Opener)];
        }, cancellationToken);
    }

    private ParseContext CreateContext(string sourceId, int index, LogInput input, LogSourceConfiguration configuration, string? positionMark) =>
        files.CreateContext(sourceId, index, input, configuration, positionMark);

    /// <summary>Keeps the last records of something that has to be read completely.</summary>
    private sealed class RecordWindow(RemoteReadOptions options)
    {
        private readonly Queue<(LogEntry Entry, long Cost)> _queue = new();
        private readonly long _limit = options.Mode == RemoteReadMode.LastBytes ? options.LastBytes : options.LastLines;
        private long _total;

        public long Dropped { get; private set; }

        public IEnumerable<LogEntry> Entries => _queue.Select(e => e.Entry);

        public void Add(LogEntry entry)
        {
            var text = entry.RawRecord ?? entry.Body;
            var cost = options.Mode == RemoteReadMode.LastBytes ? text.Length + 1 : text.AsSpan().Count('\n') + 1;
            _queue.Enqueue((entry, cost));
            _total += cost;
            while (_total > _limit && _queue.Count > 1)
            {
                _total -= _queue.Dequeue().Cost;
                Dropped++;
            }
        }
    }

    /// <summary>Lets a reader look into a stream that somebody else goes on using.</summary>
    private sealed class Unowned(Stream inner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => inner.Length;

        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
