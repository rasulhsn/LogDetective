using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Search;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Common;
using LogDetective.Infrastructure.Files.Parsing;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Docker;

public static class DockerSettings
{
    public const string ProviderId = "docker";
    public const string Endpoint = "endpoint";
    public const string Containers = "containers";
    public const string Stdout = "stdout";
    public const string Stderr = "stderr";
}

/// <summary>
/// Docker container logs (FR-040..044): historical logs with timestamps, stdout and stderr, several containers at
/// once, and live streaming. Only read operations are used; nothing is ever executed in a container.
/// </summary>
public sealed class DockerLogConnector(TimeProvider time, ILogger<DockerLogConnector> logger)
    : ILiveTailConnector, IConfigurableConnector, IConnectorDiscovery
{
    /// <summary>Replaces the HTTP transport in tests.</summary>
    internal Func<string, DockerEngineClient> ClientFactory { get; set; } = endpoint => new DockerEngineClient(endpoint);

    public string ProviderId => DockerSettings.ProviderId;

    public string DisplayName => "Docker containers";

    public LogSourceType SourceType => LogSourceType.Docker;

    public LogSourceCapabilities Capabilities { get; } = new()
    {
        SupportsLiveTail = true,
        SupportsTimeFiltering = true,
        SupportsFieldDiscovery = true,
        DefaultLookback = TimeSpan.FromHours(24),
    };

    public string? SecurityNotice =>
        "Access to the Docker engine is equivalent to administrator access on this computer. Log Detective only lists " +
        "containers and reads their logs; it never starts, stops or runs commands in containers.";

    public IReadOnlyList<SettingDescriptor> Settings { get; } =
    [
        new SettingDescriptor
        {
            Key = DockerSettings.Endpoint, Label = "Docker endpoint", Required = true, DefaultValue = DefaultEndpoint(), Group = "Connection",
            Help = "Docker Desktop on Windows: npipe:////./pipe/docker_engine. Only local endpoints are allowed.",
        },
        new SettingDescriptor
        {
            Key = DockerSettings.Containers, Label = "Containers", Kind = SettingKind.MultiChoice, Required = true, Discoverable = true, Group = "Logs",
            Help = "Container names or IDs. Use Browse to pick from the running and stopped containers.",
        },
        new SettingDescriptor { Key = DockerSettings.Stdout, Label = "Include standard output", Kind = SettingKind.Boolean, DefaultValue = "true", Group = "Logs" },
        new SettingDescriptor { Key = DockerSettings.Stderr, Label = "Include standard error", Kind = SettingKind.Boolean, DefaultValue = "true", Group = "Logs" },
    ];

    public LogSourceConfiguration CreateDefaultConfiguration() => LogSourceConfiguration.From(
        (DockerSettings.Endpoint, DefaultEndpoint()),
        (DockerSettings.Stdout, "true"),
        (DockerSettings.Stderr, "true"));

    public IReadOnlyList<string> ValidateConfiguration(LogSourceConfiguration configuration)
    {
        var errors = new List<string>();
        if (DockerEngineClient.ValidateEndpoint(configuration.Get(DockerSettings.Endpoint)) is { } endpointError)
        {
            errors.Add(endpointError);
        }

        if (ConnectorSettingValues.SplitList(configuration.Get(DockerSettings.Containers)).Count == 0)
        {
            errors.Add("Select at least one container.");
        }

        if (!configuration.GetBool(DockerSettings.Stdout, true) && !configuration.GetBool(DockerSettings.Stderr, true))
        {
            errors.Add("Include standard output, standard error, or both.");
        }

        return errors;
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        if (DockerEngineClient.ValidateEndpoint(configuration.Get(DockerSettings.Endpoint)) is { } error)
        {
            return ConnectionTestResult.Failed(error);
        }

        try
        {
            using var client = ClientFactory(configuration.Get(DockerSettings.Endpoint)!);
            var version = await client.GetVersionAsync(cancellationToken);
            var containers = await client.ListContainersAsync(cancellationToken);
            var selected = ConnectorSettingValues.SplitList(configuration.Get(DockerSettings.Containers));
            var missing = selected.Where(s => !containers.Any(c => Matches(c, s))).ToList();
            var message = $"Connected to {version}. {containers.Count} container(s) found.";
            return missing.Count == 0
                ? ConnectionTestResult.Ok(message, stopwatch.Elapsed)
                : ConnectionTestResult.Failed($"{message} Not found: {string.Join(", ", missing)}.", stopwatch.Elapsed);
        }
        catch (LogSourceException ex)
        {
            return ConnectionTestResult.Failed(ex.Message, stopwatch.Elapsed);
        }
    }

    public async Task<LogSourceMetadata> GetMetadataAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        using var client = ClientFactory(configuration.Get(DockerSettings.Endpoint)!);
        var containers = await client.ListContainersAsync(cancellationToken);
        var selected = ConnectorSettingValues.SplitList(configuration.Get(DockerSettings.Containers));
        var properties = new Dictionary<string, string> { ["Engine"] = await client.GetVersionAsync(cancellationToken) };
        foreach (var name in selected)
        {
            properties[name] = containers.FirstOrDefault(c => Matches(c, name)) is { } c
                ? $"{c.Image} · {c.Status} · created {c.Created.ToLocalTime():yyyy-MM-dd HH:mm} · {c.ShortId}"
                : "Not found";
        }

        return new LogSourceMetadata { Description = string.Join(", ", selected), Properties = properties };
    }

    public async Task<IReadOnlyList<SettingOption>> DiscoverAsync(string settingKey, LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        if (settingKey != DockerSettings.Containers)
        {
            return [];
        }

        using var client = ClientFactory(configuration.Get(DockerSettings.Endpoint) ?? DefaultEndpoint());
        return (await client.ListContainersAsync(cancellationToken))
            .OrderByDescending(c => c.State == "running").ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new SettingOption(c.Name, c.Name, $"{c.Image} · {c.Status} · {c.ShortId}"))
            .ToList();
    }

    public Task<IReadOnlyList<DiscoveredColumn>> DiscoverColumnsAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DiscoveredColumn>>([]);

    public async IAsyncEnumerable<LogEntry> QueryAsync(
        string sourceId,
        LogSourceConfiguration configuration,
        LogQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (ValidateConfiguration(configuration) is { Count: > 0 } errors)
        {
            throw new LogSourceException(SourceErrorCategory.Configuration, string.Join(" ", errors));
        }

        using var client = ClientFactory(configuration.Get(DockerSettings.Endpoint)!);
        var containers = await client.ListContainersAsync(cancellationToken);
        // Docker filters by the time the line was received; the record's own timestamp may differ, so re-check locally.
        var verify = LocalQueryFilter.Compile(new LogQuery { From = query.From, To = query.To });
        var emitted = 0;
        foreach (var name in ConnectorSettingValues.SplitList(configuration.Get(DockerSettings.Containers)))
        {
            var container = containers.FirstOrDefault(c => Matches(c, name))
                            ?? throw new LogSourceException(SourceErrorCategory.Configuration, $"Container '{name}' was not found.");
            var reader = new ContainerRecordReader(sourceId, container, time.GetUtcNow());
            await foreach (var line in client.ReadLogsAsync(container.Id,
                               configuration.GetBool(DockerSettings.Stdout, true), configuration.GetBool(DockerSettings.Stderr, true),
                               query.From, query.To, tail: null, follow: false, cancellationToken))
            {
                if (reader.Push(line) is { } entry && verify.Matches(entry))
                {
                    yield return entry;
                    if (++emitted >= query.MaxResults)
                    {
                        yield break;
                    }
                }
            }

            foreach (var entry in reader.Flush())
            {
                if (verify.Matches(entry))
                {
                    yield return entry;
                    emitted++;
                }
            }
        }
    }

    public async IAsyncEnumerable<TailEvent> TailAsync(
        string sourceId,
        LogSourceConfiguration configuration,
        TailOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (ValidateConfiguration(configuration) is { Count: > 0 } errors)
        {
            throw new LogSourceException(SourceErrorCategory.Configuration, string.Join(" ", errors));
        }

        var endpoint = configuration.Get(DockerSettings.Endpoint)!;
        using var listClient = ClientFactory(endpoint);
        var containers = await listClient.ListContainersAsync(cancellationToken);
        var channel = Channel.CreateBounded<TailEvent>(new BoundedChannelOptions(2048) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var tasks = ConnectorSettingValues.SplitList(configuration.Get(DockerSettings.Containers)).Select(name => Task.Run(async () =>
        {
            var container = containers.FirstOrDefault(c => Matches(c, name));
            if (container is null)
            {
                await channel.Writer.WriteAsync(new TailNotice(sourceId, $"Container '{name}' was not found.", TailNoticeKind.FileMissing), cts.Token);
                return;
            }

            using var client = ClientFactory(endpoint);
            var reader = new ContainerRecordReader(sourceId, container, time.GetUtcNow());
            await foreach (var line in client.ReadLogsAsync(container.Id,
                               configuration.GetBool(DockerSettings.Stdout, true), configuration.GetBool(DockerSettings.Stderr, true),
                               since: null, until: null, tail: options.InitialLines, follow: true, cts.Token))
            {
                // A live stream cannot wait for the next line to finish a record: each line is shown as it arrives.
                await channel.Writer.WriteAsync(new TailRecord(reader.Single(line)), cts.Token);
            }

            await channel.Writer.WriteAsync(new TailNotice(sourceId, $"The log stream of '{container.Name}' ended (container stopped).", TailNoticeKind.Info), cts.Token);
        }, cts.Token)).ToArray();

        _ = Task.WhenAll(tasks).ContinueWith(t =>
        {
            if (t.Exception is not null)
            {
                logger.LogInformation(t.Exception.GetBaseException(), "Docker tail ended with an error");
            }

            channel.Writer.TryComplete(t.Exception?.GetBaseException());
        }, TaskScheduler.Default);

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

    private static string DefaultEndpoint() =>
        OperatingSystem.IsWindows() ? DockerEngineClient.DefaultWindowsEndpoint : DockerEngineClient.DefaultUnixEndpoint;

    private static bool Matches(DockerContainer container, string nameOrId) =>
        string.Equals(container.Name, nameOrId, StringComparison.OrdinalIgnoreCase) ||
        (nameOrId.Length >= 6 && container.Id.StartsWith(nameOrId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Turns the lines of one container into records. Exception continuation lines ("   at ...") are joined to the
    /// line before them, separately for stdout and stderr.
    /// </summary>
    internal sealed class ContainerRecordReader
    {
        private static readonly PlainTextParser LineParser = new(headerMode: false);
        private readonly string _sourceId;
        private readonly DockerContainer _container;
        private readonly DateTimeOffset _observedAt;
        private readonly Dictionary<DockerStream, (MultilineAggregator Aggregator, Dictionary<long, DateTimeOffset?> Times)> _streams = [];
        private readonly IReadOnlyDictionary<string, object?> _resource;
        private long _lineNumber;

        public ContainerRecordReader(string sourceId, DockerContainer container, DateTimeOffset observedAt)
        {
            _sourceId = sourceId;
            _container = container;
            _observedAt = observedAt;
            _resource = new Dictionary<string, object?>
            {
                ["container.id"] = container.Id,
                ["container.name"] = container.Name,
                ["container.image.name"] = container.Image,
            };
        }

        public LogEntry? Push(DockerLogLine line)
        {
            if (!_streams.TryGetValue(line.Stream, out var state))
            {
                state = (new MultilineAggregator(LineParser), []);
                _streams[line.Stream] = state;
            }

            var number = ++_lineNumber;
            state.Times[number] = line.Timestamp;
            return state.Aggregator.Push(line.Text, number) is { } record ? ToEntry(record, line.Stream, state.Times) : null;
        }

        public IEnumerable<LogEntry> Flush()
        {
            foreach (var (stream, state) in _streams)
            {
                if (state.Aggregator.Flush() is { } record)
                {
                    yield return ToEntry(record, stream, state.Times);
                }
            }
        }

        public LogEntry Single(DockerLogLine line)
        {
            var number = ++_lineNumber;
            return Normalize([line.Text], line.Timestamp, number, line.Stream);
        }

        private LogEntry ToEntry(RawRecord record, DockerStream stream, Dictionary<long, DateTimeOffset?> times)
        {
            times.TryGetValue(record.FirstLineNumber, out var timestamp);
            foreach (var key in times.Keys.Where(k => k <= record.FirstLineNumber + record.Lines.Count - 1).ToList())
            {
                times.Remove(key);
            }

            return Normalize(record.Lines, timestamp, record.FirstLineNumber, stream);
        }

        private LogEntry Normalize(IReadOnlyList<string> lines, DateTimeOffset? timestamp, long number, DockerStream stream)
        {
            var context = new ParseContext
            {
                SourceId = _sourceId,
                InputIndex = 0,
                InputName = _container.Name,
                Resource = _resource,
                AssumeUtcForUnzoned = true,
                ObservedAt = _observedAt,
            };

            var entry = TextRecordNormalizer.Normalize(
                lines, timestamp, $"docker:{_container.ShortId}:{number}", $"{_container.Name}:{number}", context,
                new Dictionary<string, object?> { ["docker.stream"] = stream == DockerStream.Stderr ? "stderr" : "stdout" });

            return entry with
            {
                ServiceName = entry.ServiceName ??
                              (_container.Labels.TryGetValue("com.docker.compose.service", out var service) ? service : _container.Name),
                HostName = entry.HostName ?? _container.ShortId,
            };
        }
    }
}
