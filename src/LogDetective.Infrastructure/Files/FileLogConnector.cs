using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Parsing;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Common;
using LogDetective.Infrastructure.Files.Indexing;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Files.Reading;
using LogDetective.Infrastructure.Files.Tail;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Files;

/// <summary>
/// Local file connector: plain text, JSON Lines, JSON arrays, CSV, gzip and zip (FR-007..015).
/// Files are streamed record by record; nothing is loaded whole into memory. All filtering is local.
/// </summary>
public sealed class FileLogConnector(
    FileConnectorOptions options, ParserFactory parsers, FileIndexStore indexes, TimeProvider time, ILogger<FileLogConnector> logger)
    : ILiveTailConnector, IConfigurableConnector, ISourceIndexer
{
    private readonly IndexedFileReader _indexed = new(indexes, options);
    private readonly RecordReader _records = new(parsers, options);

    public string? SecurityNotice => null;

    // Built on every read: the list of formats includes the parser profiles of the open workspace.
    public IReadOnlyList<SettingDescriptor> Settings =>
    [
        new SettingDescriptor
        {
            Key = FileSourceSettings.Paths, Label = "Files and folders", Kind = SettingKind.MultiChoice, Required = true, Group = "Files",
            Help = "One path per line. Folders are expanded to the log files they contain; .gz and .zip are read directly.",
        },
        new SettingDescriptor
        {
            Key = FileSourceSettings.Parser, Label = "Format", Kind = SettingKind.Choice, DefaultValue = "auto", Group = "Parsing",
            Options = [.. parsers.Available.Select(p => new SettingOption(p.Id, p.DisplayName))],
        },
        new SettingDescriptor
        {
            Key = FileSourceSettings.Encoding, Label = "Encoding", Kind = SettingKind.Choice, DefaultValue = "auto", Group = "Parsing",
            Options =
            [
                new("auto", "Automatic detection"), new("utf-8", "UTF-8"), new("utf-16", "UTF-16 LE"),
                new("utf-16BE", "UTF-16 BE"), new("windows-1252", "Windows-1252"),
            ],
        },
        new SettingDescriptor
        {
            Key = FileSourceSettings.UnzonedTimestamps, Label = "Timestamps without zone are", Kind = SettingKind.Choice, DefaultValue = "", Group = "Parsing",
            Options = [new(string.Empty, "As in the application settings"), new("local", "Local time"), new("utc", "UTC")],
        },
        new SettingDescriptor
        {
            Key = FileSourceSettings.RecordStartPattern, Label = "Record start pattern", Group = "Parsing", Placeholder = @"^\d{4}-\d{2}-\d{2}",
            Help = "Optional regular expression for the first line of a multi-line record.",
        },
        new SettingDescriptor
        {
            Key = FileSourceSettings.IncludeRotated, Label = "Include rotated files (app.log.1, app.log.2.gz, app-2026-12-04.log)",
            Kind = SettingKind.Boolean, DefaultValue = "false", Group = "Files",
        },
    ];

    public LogSourceConfiguration CreateDefaultConfiguration() => LogSourceConfiguration.From((FileSourceSettings.Parser, "auto"));

    public string ProviderId => FileSourceSettings.ProviderId;

    public string DisplayName => "Local files";

    public LogSourceType SourceType => LogSourceType.File;

    public LogSourceCapabilities Capabilities { get; } = new()
    {
        IsLocal = true,
        SupportsLiveTail = true,
        SupportsFieldDiscovery = true,
        SupportsStableOrdering = true,
        SupportsRegex = true,
        SupportsFullTextSearch = true,
        SupportsSubstringSearch = true,
        SupportsTimeFiltering = true,
        SupportsSeverityFiltering = true,
    };

    public IReadOnlyList<string> ValidateConfiguration(LogSourceConfiguration configuration)
    {
        var errors = new List<string>();
        var paths = FileSourceSettings.SplitPaths(configuration.Get(FileSourceSettings.Paths));
        if (paths.Count == 0)
        {
            errors.Add("No file or folder is configured.");
        }

        foreach (var path in paths)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                errors.Add($"'{path}' does not exist.");
            }
        }

        errors.AddRange(ValidateParsing(configuration));
        return errors;
    }

    /// <summary>Checks the settings that are about the content of files and not about where they are.</summary>
    internal IReadOnlyList<string> ValidateParsing(LogSourceConfiguration configuration)
    {
        var errors = new List<string>();
        var parser = configuration.Get(FileSourceSettings.Parser);
        if (parser is not null && !parsers.IsKnown(parser) && parser != "json")
        {
            errors.Add(parser.StartsWith(ParserProfile.SettingPrefix, StringComparison.Ordinal)
                ? "The parser profile of this source no longer exists. Choose another format."
                : $"Unknown parser '{parser}'.");
        }

        var encoding = configuration.Get(FileSourceSettings.Encoding);
        if (encoding is not null && encoding != "auto")
        {
            try
            {
                EncodingDetector.Resolve(encoding);
            }
            catch (ArgumentException)
            {
                errors.Add($"Unknown encoding '{encoding}'.");
            }
        }

        if (configuration.Get(FileSourceSettings.RecordStartPattern) is { } pattern)
        {
            if (SafeRegex.Validate(pattern) is { } problem)
            {
                errors.Add($"Invalid record start pattern: {problem}");
            }
        }

        return errors;
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var errors = ValidateConfiguration(configuration);
        if (errors.Count > 0)
        {
            return ConnectionTestResult.Failed(string.Join(" ", errors), stopwatch.Elapsed);
        }

        try
        {
            var inputs = ResolveInputs(configuration);
            foreach (var input in inputs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await using var stream = await input.OpenAsync(cancellationToken);
                _ = stream.ReadByte();
            }

            var size = inputs.Select(i => i.PhysicalPath).Distinct().Sum(p => new FileInfo(p).Length);
            return ConnectionTestResult.Ok(
                $"{inputs.Count} readable input(s), {ByteText.Format(size)} on disk.", stopwatch.Elapsed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return ConnectionTestResult.Failed(ex.Message, stopwatch.Elapsed);
        }
    }

    public async Task<LogSourceMetadata> GetMetadataAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var inputs = ResolveInputs(configuration);
        var properties = new Dictionary<string, string>
        {
            ["inputs"] = inputs.Count.ToString(),
            ["unzonedTimestamps"] = AssumeUtc(configuration) ? "Interpreted as UTC" : "Interpreted as local time",
        };

        var fields = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (inputs.Count > 0)
        {
            var prepared = await PreparedInput.PrepareAsync(inputs[0], configuration, cancellationToken);
            properties["parser"] = prepared.IsJsonArray ? "json" : prepared.Format.ParserId;
            properties["parserConfidence"] = prepared.Format.Confidence.ToString("P0");
            properties["parserConfident"] = prepared.Format.IsConfident.ToString();
            properties["parserExplanation"] = prepared.Format.Explanation;
            properties["encoding"] = prepared.Encoding.Name;
            properties["encodingConfidence"] = prepared.Encoding.Confidence.ToString();
            properties["encodingExplanation"] = prepared.Encoding.Reason;

            var count = 0;
            await foreach (var entry in ReadInputAsync("metadata", 0, prepared, configuration, null, cancellationToken))
            {
                foreach (var key in entry.Attributes.Keys)
                {
                    fields.Add(key);
                }

                if (++count >= 200)
                {
                    break;
                }
            }
        }

        return new LogSourceMetadata
        {
            Description = string.Join(Environment.NewLine, inputs.Select(i => i.DisplayName)),
            Fields = fields.Select(f => new SourceField(f)).ToList(),
            Properties = properties,
        };
    }

    public async IAsyncEnumerable<LogEntry> QueryAsync(
        string sourceId,
        LogSourceConfiguration configuration,
        LogQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var inputs = ResolveInputs(configuration);
        for (var index = 0; index < inputs.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prepared = await PreparedInput.PrepareAsync(inputs[index], configuration, cancellationToken);
            logger.LogDebug(
                "Reading input {Index} with parser {Parser} ({Confidence:P0}) and encoding {Encoding}",
                index, prepared.Format.ParserId, prepared.Format.Confidence, prepared.Encoding.Name);

            await foreach (var entry in ReadInputAsync(sourceId, index, prepared, configuration, query.Hints, cancellationToken))
            {
                yield return entry;
            }
        }
    }

    public async IAsyncEnumerable<TailEvent> TailAsync(
        string sourceId,
        LogSourceConfiguration configuration,
        TailOptions tailOptions,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var inputs = LogFileSet.Resolve(FileSourceSettings.SplitPaths(configuration.Get(FileSourceSettings.Paths)), includeRotated: false)
            .Where(i => i.IsTailable)
            .ToList();
        if (inputs.Count == 0)
        {
            throw new LogSourceException(SourceErrorCategory.UnsupportedQuery,
                "Live tail needs at least one uncompressed file.");
        }

        var followers = inputs.Select((input, index) => new Func<ChannelWriter<TailEvent>, CancellationToken, Task>((writer, stop) =>
            new FileTailer(input, index, sourceId, configuration, tailOptions, CreateContext, parsers, options, logger).RunAsync(writer, stop)));
        await foreach (var item in TailStreams.MergeAsync(followers, cancellationToken))
        {
            yield return item;
        }
    }

    private async IAsyncEnumerable<LogEntry> ReadInputAsync(
        string sourceId,
        int index,
        PreparedInput prepared,
        LogSourceConfiguration configuration,
        LogQuery? hints,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var context = CreateContext(sourceId, index, prepared.Input, configuration);

        if (prepared.Input.IsTailable && !prepared.IsJsonArray)
        {
            await foreach (var entry in _indexed.ReadAsync(Reading(prepared, context, configuration), hints, cancellationToken))
            {
                yield return entry;
            }

            yield break;
        }

        await foreach (var entry in _records.ReadAsync(prepared, context, configuration, cancellationToken))
        {
            yield return entry;
        }
    }

    private FileReading Reading(PreparedInput prepared, ParseContext context, LogSourceConfiguration configuration)
    {
        var pattern = configuration.Get(FileSourceSettings.RecordStartPattern);
        return new FileReading(prepared, context, () => parsers.Create(prepared.Format, pattern), pattern);
    }

    public async Task<IndexResult> BuildIndexAsync(LogSourceConfiguration configuration, IProgress<IndexProgress> progress, CancellationToken cancellationToken)
    {
        var inputs = ResolveInputs(configuration).Select(i => (Input: i, Size: i.IsTailable ? new FileInfo(i.PhysicalPath).Length : 0)).ToList();
        var (total, done, indexed) = (inputs.Sum(i => i.Size), 0L, 0);
        foreach (var (input, size) in inputs.Where(i => i.Input.IsTailable))
        {
            var prepared = await PreparedInput.PrepareAsync(input, configuration, cancellationToken);
            var before = done;
            var position = new PositionProgress(p => progress.Report(new IndexProgress(input.DisplayName, before + Math.Min(p, size), total)));
            var context = CreateContext("index", 0, input, configuration);
            if (!prepared.IsJsonArray && await _indexed.BuildAsync(Reading(prepared, context, configuration), position, cancellationToken))
            {
                indexed++;
            }

            done += size;
            progress.Report(new IndexProgress(input.DisplayName, done, total));
        }

        return new IndexResult(indexed, inputs.Count - indexed);
    }

    /// <summary>Unlike <see cref="Progress{T}"/> it reports at once and in order.</summary>
    private sealed class PositionProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    private ParseContext CreateContext(string sourceId, int index, LogInput input, LogSourceConfiguration configuration) =>
        CreateContext(sourceId, index, input, configuration, null);

    /// <param name="positionMark">See <see cref="ParseContext.PositionMark"/>; null when positions are line numbers.</param>
    internal ParseContext CreateContext(string sourceId, int index, LogInput input, LogSourceConfiguration configuration, string? positionMark) => new()
    {
        PositionMark = positionMark ?? ":",
        SourceId = sourceId,
        InputIndex = index,
        InputName = input.DisplayName,
        AssumeUtcForUnzoned = AssumeUtc(configuration),
        ObservedAt = time.GetUtcNow(),
        Resource = new Dictionary<string, object?>
        {
            ["log.file.name"] = input.DisplayName,
            ["log.file.path"] = input.PhysicalPath,
        },
    };

    private bool AssumeUtc(LogSourceConfiguration configuration) =>
        configuration.Get(FileSourceSettings.UnzonedTimestamps) switch
        {
            "utc" => true,
            "local" => false,
            _ => options.AssumeUtcForUnzoned,
        };

    private static IReadOnlyList<LogInput> ResolveInputs(LogSourceConfiguration configuration)
    {
        try
        {
            return LogFileSet.Resolve(
                FileSourceSettings.SplitPaths(configuration.Get(FileSourceSettings.Paths)),
                configuration.GetBool(FileSourceSettings.IncludeRotated));
        }
        catch (FileNotFoundException ex)
        {
            throw new LogSourceException(SourceErrorCategory.SourceUnavailable, ex.Message, isRetryable: true, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new LogSourceException(SourceErrorCategory.Authorization, ex.Message, inner: ex);
        }
        catch (InvalidDataException ex)
        {
            throw new LogSourceException(SourceErrorCategory.Parsing, $"Archive could not be read: {ex.Message}", inner: ex);
        }
    }
}
