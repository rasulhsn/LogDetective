using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Common;
using LogDetective.Infrastructure.Files.Reading;

namespace LogDetective.Infrastructure.OpenTelemetry;

public static class OtlpSettings
{
    public const string ProviderId = "opentelemetry";
    public const string Port = "port";
    public const int DefaultPort = 4318;
}

/// <summary>
/// OpenTelemetry logs and traces. Past data comes from files with OTLP JSON, as the "file" exporter of the OpenTelemetry
/// Collector writes them; live data is received over OTLP/HTTP from programs on this computer.
/// </summary>
public sealed class OtlpLogConnector(TimeProvider time) : ILiveTailConnector, IConfigurableConnector
{
    /// <summary>One line of a file exporter is one batch, so lines are much longer than log lines.</summary>
    private const int MaxMessageChars = 64 * 1024 * 1024;

    public string ProviderId => OtlpSettings.ProviderId;

    public string DisplayName => "OpenTelemetry (OTLP)";

    public LogSourceType SourceType => LogSourceType.OpenTelemetry;

    public LogSourceCapabilities Capabilities { get; } = new()
    {
        IsLocal = true, SupportsLiveTail = true, SupportsFieldDiscovery = true, SupportsStableOrdering = true, SupportsRegex = true,
        SupportsFullTextSearch = true, SupportsSubstringSearch = true, SupportsTimeFiltering = true, SupportsSeverityFiltering = true,
    };

    public string? SecurityNotice =>
        "While a live tail of this source runs, programs on this computer can send telemetry to the port below. Other computers cannot reach it. Received data is shown, not stored.";

    public IReadOnlyList<SettingDescriptor> Settings { get; } =
    [
        new SettingDescriptor
        {
            Key = FileSourceSettings.Paths, Label = "Files and folders with OTLP JSON", Kind = SettingKind.MultiChoice, Group = "Recorded data",
            Help = "Files written by the 'file' exporter of the OpenTelemetry Collector (format json); .gz and .zip are read directly. One path per line; needed for searching.",
        },
        new SettingDescriptor
        {
            Key = OtlpSettings.Port, Label = "Port for live data (OTLP/HTTP)", Kind = SettingKind.Number, DefaultValue = OtlpSettings.DefaultPort.ToString(), Group = "Live data",
            Help = "Set OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4318 and OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf in the program that sends the data.",
        },
    ];

    public LogSourceConfiguration CreateDefaultConfiguration() => LogSourceConfiguration.From((OtlpSettings.Port, OtlpSettings.DefaultPort.ToString()));

    public IReadOnlyList<string> ValidateConfiguration(LogSourceConfiguration configuration)
    {
        var errors = FileSourceSettings.SplitPaths(configuration.Get(FileSourceSettings.Paths)).Where(p => !File.Exists(p) && !Directory.Exists(p)).Select(p => $"'{p}' does not exist.").ToList();
        if (configuration.GetInt(OtlpSettings.Port, OtlpSettings.DefaultPort) is < 1 or > 65535)
        {
            errors.Add("The port must be between 1 and 65535.");
        }

        return errors;
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        if (ValidateConfiguration(configuration) is { Count: > 0 } errors)
        {
            return ConnectionTestResult.Failed(string.Join(" ", errors));
        }

        try
        {
            if (Resolve(configuration) is not { Count: > 0 } inputs)
            {
                return ConnectionTestResult.Ok("No files are configured. The source can only be used for a live tail.", watch.Elapsed);
            }

            await foreach (var entry in QueryAsync("test", configuration, new LogQuery(), cancellationToken))
            {
                return entry.ParseDiagnostic is null
                    ? ConnectionTestResult.Ok($"{inputs.Count} file(s) with OTLP data.", watch.Elapsed)
                    : ConnectionTestResult.Failed(entry.ParseDiagnostic, watch.Elapsed);
            }

            return ConnectionTestResult.Failed("The files contain no OTLP logs or spans.", watch.Elapsed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return ConnectionTestResult.Failed(ex.Message, watch.Elapsed);
        }
    }

    public async Task<LogSourceMetadata> GetMetadataAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var fields = new SortedSet<string>(StringComparer.Ordinal);
        var services = new SortedSet<string>(StringComparer.Ordinal);
        var count = 0;
        await foreach (var entry in QueryAsync("metadata", configuration, new LogQuery(), cancellationToken))
        {
            fields.UnionWith(entry.Attributes.Keys);
            services.Add(entry.ServiceName ?? "(unknown)");
            if (++count == 200)
            {
                break;
            }
        }

        return new LogSourceMetadata
        {
            Description = string.Join(Environment.NewLine, Resolve(configuration).Select(i => i.DisplayName)),
            Fields = fields.Select(f => new SourceField(f)).ToList(),
            Properties = new Dictionary<string, string> { ["services"] = string.Join(", ", services) },
        };
    }

    public async IAsyncEnumerable<LogEntry> QueryAsync(
        string sourceId, LogSourceConfiguration configuration, LogQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var inputs = Resolve(configuration);
        if (inputs.Count == 0)
        {
            throw new LogSourceException(SourceErrorCategory.Configuration, "No files are configured. Without files, this source can only be used for a live tail.");
        }

        for (var index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index];
            var origin = new Dictionary<string, object?> { ["log.file.name"] = input.DisplayName, ["log.file.path"] = input.PhysicalPath };
            using var reader = new LineReader(await input.OpenAsync(cancellationToken), Encoding.UTF8, MaxMessageChars);
            var line = 0L;
            StringBuilder? document = null;
            while (await reader.ReadLineAsync(cancellationToken) is { } text)
            {
                line++;
                if (document is not null)
                {
                    if (document.Length + text.Length > MaxMessageChars)
                    {
                        throw new LogSourceException(SourceErrorCategory.Parsing, $"{input.DisplayName} is one JSON document larger than {MaxMessageChars / (1024 * 1024)} MB. Write one message per line instead.");
                    }

                    document.Append(text).Append('\n');
                    continue;
                }

                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                if (line == 1 && text.Trim() == "{")
                {
                    // A formatted document over many lines instead of one message per line.
                    document = new StringBuilder(text).Append('\n');
                    continue;
                }

                foreach (var entry in Parse(text, sourceId, $"{index}:{line}", origin))
                {
                    yield return entry;
                }
            }

            if (document is not null)
            {
                foreach (var entry in Parse(document.ToString(), sourceId, $"{index}:1", origin))
                {
                    yield return entry;
                }
            }
        }
    }

    public async IAsyncEnumerable<TailEvent> TailAsync(
        string sourceId, LogSourceConfiguration configuration, TailOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var port = configuration.GetInt(OtlpSettings.Port, OtlpSettings.DefaultPort);
        using var receiver = new OtlpReceiver(port);
        yield return new TailNotice(sourceId, $"Waiting for OpenTelemetry data at http://localhost:{port}.", TailNoticeKind.Info);
        var message = 0L;
        var origin = new Dictionary<string, object?>();
        await foreach (var item in TailStreams.MergeAsync([(writer, stop) => receiver.RunAsync(async document =>
                       {
                           foreach (var entry in OtlpReader.Read(document.RootElement, sourceId, $"live:{++message}", origin, time.GetUtcNow()))
                           {
                               await writer.WriteAsync(new TailRecord(entry), stop);
                           }
                       }, stop)], cancellationToken))
        {
            yield return item;
        }
    }

    private static IReadOnlyList<LogInput> Resolve(LogSourceConfiguration configuration)
    {
        try
        {
            return LogFileSet.Resolve(FileSourceSettings.SplitPaths(configuration.Get(FileSourceSettings.Paths)), includeRotated: false);
        }
        catch (FileNotFoundException ex)
        {
            throw new LogSourceException(SourceErrorCategory.SourceUnavailable, ex.Message, isRetryable: true, ex);
        }
    }

    private List<LogEntry> Parse(string text, string sourceId, string id, Dictionary<string, object?> origin)
    {
        string problem;
        try
        {
            using var document = JsonDocument.Parse(text);
            if (OtlpReader.IsExport(document.RootElement))
            {
                return OtlpReader.Read(document.RootElement, sourceId, id, origin, time.GetUtcNow()).ToList();
            }

            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("resourceMetrics", out _))
            {
                return [];
            }

            problem = "This is JSON, but not an OTLP message with logs or spans.";
        }
        catch (JsonException ex)
        {
            problem = $"The OTLP message cannot be read: {ex.Message}";
        }

        // Kept as a record, so damaged data is visible instead of silently missing.
        var shown = text.Length > 10_000 ? text[..10_000] : text;
        return [new LogEntry { RecordId = id, SourceId = sourceId, Body = shown, RawRecord = shown, ObservedTimestamp = time.GetUtcNow(), Resource = origin, ParseDiagnostic = problem, ParseProblem = ParseProblem.InvalidContent }];
    }
}
