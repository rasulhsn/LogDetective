using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Files.Reading;
using LogDetective.Infrastructure.Files.Tail;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Files;

/// <summary>
/// Local file connector: plain text, JSON Lines, JSON arrays, CSV, gzip and zip (FR-007..015).
/// Files are streamed record by record; nothing is loaded whole into memory. All filtering is local.
/// </summary>
public sealed class FileLogConnector(FileConnectorOptions options, TimeProvider time, ILogger<FileLogConnector> logger)
    : ILiveTailConnector, IConfigurableConnector
{
    public string? SecurityNotice => null;

    public IReadOnlyList<SettingDescriptor> Settings { get; } =
    [
        new SettingDescriptor
        {
            Key = FileSourceSettings.Paths, Label = "Files and folders", Kind = SettingKind.MultiChoice, Required = true, Group = "Files",
            Help = "One path per line. Folders are expanded to the log files they contain; .gz and .zip are read directly.",
        },
        new SettingDescriptor
        {
            Key = FileSourceSettings.Parser, Label = "Format", Kind = SettingKind.Choice, DefaultValue = "auto", Group = "Parsing",
            Options = [.. ParserFactory.Available.Select(p => new SettingOption(p.Id, p.DisplayName))],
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

        var parser = configuration.Get(FileSourceSettings.Parser);
        if (parser is not null && ParserFactory.Available.All(p => p.Id != parser) && parser != "json")
        {
            errors.Add($"Unknown parser '{parser}'.");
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
            try
            {
                _ = new Regex(pattern);
            }
            catch (ArgumentException ex)
            {
                errors.Add($"Invalid record start pattern: {ex.Message}");
            }
        }

        return errors;
    }

    public Task<ConnectionTestResult> TestConnectionAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var errors = ValidateConfiguration(configuration);
        if (errors.Count > 0)
        {
            return Task.FromResult(ConnectionTestResult.Failed(string.Join(" ", errors), stopwatch.Elapsed));
        }

        try
        {
            var inputs = ResolveInputs(configuration);
            foreach (var input in inputs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var stream = input.Open();
                _ = stream.ReadByte();
            }

            var size = inputs.Select(i => i.PhysicalPath).Distinct().Sum(p => new FileInfo(p).Length);
            return Task.FromResult(ConnectionTestResult.Ok(
                $"{inputs.Count} readable input(s), {FormatSize(size)} on disk.", stopwatch.Elapsed));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Task.FromResult(ConnectionTestResult.Failed(ex.Message, stopwatch.Elapsed));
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
            await foreach (var entry in ReadInputAsync("metadata", 0, prepared, configuration, cancellationToken))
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

            await foreach (var entry in ReadInputAsync(sourceId, index, prepared, configuration, cancellationToken))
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

        var channel = Channel.CreateBounded<TailEvent>(new BoundedChannelOptions(1024)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
        });

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tasks = inputs.Select((input, index) => Task.Run(async () =>
        {
            var tailer = new FileTailer(input, index, sourceId, configuration, tailOptions, CreateContext, options, logger);
            await tailer.RunAsync(channel.Writer, cts.Token);
        }, cts.Token)).ToArray();

        _ = Task.WhenAll(tasks).ContinueWith(t => channel.Writer.TryComplete(t.Exception?.GetBaseException()), TaskScheduler.Default);

        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
            {
                yield return item;
            }
        }
        finally
        {
            await cts.CancelAsync();
        }
    }

    private async IAsyncEnumerable<LogEntry> ReadInputAsync(
        string sourceId,
        int index,
        PreparedInput prepared,
        LogSourceConfiguration configuration,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var context = CreateContext(sourceId, index, prepared.Input, configuration);

        if (prepared.IsJsonArray)
        {
            await foreach (var entry in ReadJsonArrayAsync(prepared, context, cancellationToken))
            {
                yield return entry;
            }

            yield break;
        }

        var parser = ParserFactory.Create(prepared.Format, configuration.Get(FileSourceSettings.RecordStartPattern));
        var aggregator = new MultilineAggregator(parser, options.MaxRecordLines, options.MaxRecordChars);
        using var reader = prepared.OpenReader();
        long lineNumber = 0;
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            // ReadLineAsync serves buffered lines without observing the token; check it explicitly.
            cancellationToken.ThrowIfCancellationRequested();
            lineNumber++;
            if (aggregator.Push(line, lineNumber) is { } record && parser.Parse(record, context) is { } entry)
            {
                yield return entry;
            }
        }

        if (aggregator.Flush() is { } last && parser.Parse(last, context) is { } lastEntry)
        {
            yield return lastEntry;
        }
    }

    private static async IAsyncEnumerable<LogEntry> ReadJsonArrayAsync(
        PreparedInput prepared,
        ParseContext context,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var stream = prepared.Input.Open();
        long index = 0;
        var elements = JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(stream, cancellationToken: cancellationToken);
        await using var enumerator = elements.GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            JsonElement element = default;
            JsonException? failure = null;
            var hasNext = false;
            try
            {
                hasNext = await enumerator.MoveNextAsync();
                if (hasNext)
                {
                    element = enumerator.Current;
                }
            }
            catch (JsonException ex)
            {
                failure = ex;
            }

            if (failure is not null)
            {
                // The array is broken from here on; report it as a malformed record and stop this input.
                yield return new LogEntry
                {
                    RecordId = context.RecordId(index + 1),
                    SourceId = context.SourceId,
                    Body = $"JSON array could not be read beyond element {index}: {failure.Message}",
                    ObservedTimestamp = context.ObservedAt,
                    Resource = context.Resource,
                    ParseDiagnostic = failure.Message,
                };
                yield break;
            }

            if (!hasNext)
            {
                yield break;
            }

            index++;
            yield return JsonRecordNormalizer.Normalize(
                element, element.GetRawText(), context.RecordId(index), $"{context.InputName}[{index - 1}]", context);
        }
    }

    private ParseContext CreateContext(string sourceId, int index, LogInput input, LogSourceConfiguration configuration) => new()
    {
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

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB",
    };
}
