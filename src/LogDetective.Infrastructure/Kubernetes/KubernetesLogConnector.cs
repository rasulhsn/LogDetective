using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Search;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Common;
using LogDetective.Infrastructure.Files.Reading;
using LogDetective.Infrastructure.Remote;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Kubernetes;

public static class KubernetesSettings
{
    public const string ProviderId = "kubernetes";
    public const string Namespace = "namespace";
    public const string Selector = "labelSelector";
    public const string Pods = "pods";
    public const string Container = "container";
    public const string Previous = "previous";
}

/// <summary>
/// Logs of Kubernetes pods, read through the API server. Only GET requests for namespaces, pods and their logs are ever
/// sent, so an account with <c>get</c> and <c>list</c> on <c>pods</c> and <c>get</c> on <c>pods/log</c> is enough.
/// </summary>
/// <remarks>Kubernetes keeps only the logs of existing pods, and only until they are rotated on the node.</remarks>
public sealed class KubernetesLogConnector(ISecretStore secrets, IHttpHandlerProvider handlers, TimeProvider time, ILogger<KubernetesLogConnector> logger)
    : ILiveTailConnector, IConfigurableConnector, IConnectorDiscovery
{
    private const string Kind = "Kubernetes";
    private const string DefaultUrl = "http://localhost:8001";
    private const int MaxStreams = 100;
    private const int MaxLineChars = 1024 * 1024;

    private sealed record PodContainer(string Pod, string Namespace, string Container, string Node, IReadOnlyDictionary<string, string> Labels, int Restarts);

    public string ProviderId => KubernetesSettings.ProviderId;

    public string DisplayName => "Kubernetes pods";

    public LogSourceType SourceType => LogSourceType.Kubernetes;

    public LogSourceCapabilities Capabilities { get; } = new()
    {
        SupportsLiveTail = true, SupportsTimeFiltering = true, SupportsFieldDiscovery = true, DefaultLookback = TimeSpan.FromHours(24),
    };

    public string? SecurityNotice =>
        "Easiest and safest: run 'kubectl proxy' and use http://localhost:8001 without authentication; kubectl then signs in for you. " +
        "With a token, use an account that may only read pods and their logs.";

    public IReadOnlyList<SettingDescriptor> Settings { get; } =
    [
        .. HttpSourceSettings.Connection(DefaultUrl, includeApiKey: false),
        new SettingDescriptor { Key = KubernetesSettings.Namespace, Label = "Namespace", Required = true, DefaultValue = "default", Discoverable = true, Group = "Logs" },
        new SettingDescriptor
        {
            Key = KubernetesSettings.Selector, Label = "Label selector", Placeholder = "app=orders,tier!=cache", Group = "Logs",
            Help = "Pods are looked up at every search, so replaced pods are found too.",
        },
        new SettingDescriptor
        {
            Key = KubernetesSettings.Pods, Label = "Pods", Kind = SettingKind.MultiChoice, Discoverable = true, Group = "Logs",
            Help = "Optional. Empty means every pod that the selector matches.",
        },
        new SettingDescriptor { Key = KubernetesSettings.Container, Label = "Container", Placeholder = "all containers", Group = "Logs" },
        new SettingDescriptor
        {
            Key = KubernetesSettings.Previous, Label = "Include the previous run of restarted containers", Kind = SettingKind.Boolean, DefaultValue = "true", Group = "Logs",
        },
    ];

    public LogSourceConfiguration CreateDefaultConfiguration() => LogSourceConfiguration.From(
        (HttpSourceSettings.BaseUrl, DefaultUrl), (HttpSourceSettings.AuthMode, HttpSourceSettings.AuthNone), (KubernetesSettings.Namespace, "default"), (KubernetesSettings.Previous, "true"));

    public IReadOnlyList<string> ValidateConfiguration(LogSourceConfiguration configuration)
    {
        var errors = new List<string>();
        HttpSourceSettings.Validate(configuration, errors);
        if (configuration.Get(KubernetesSettings.Namespace) is null)
        {
            errors.Add("The namespace is required.");
        }

        return errors;
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var client = await ConnectAsync(configuration, cancellationToken);
            var containers = await ListAsync(client, configuration, cancellationToken);
            return containers.Count == 0
                ? ConnectionTestResult.Failed("Connected, but no pod matches the namespace, selector and pod names.", watch.Elapsed)
                : ConnectionTestResult.Ok($"Connected. {containers.Select(c => c.Pod).Distinct().Count()} pod(s) with {containers.Count} container(s) match.", watch.Elapsed);
        }
        catch (LogSourceException ex)
        {
            return ConnectionTestResult.Failed(ex.Message, watch.Elapsed);
        }
    }

    public async Task<LogSourceMetadata> GetMetadataAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        using var client = await ConnectAsync(configuration, cancellationToken);
        var containers = await ListAsync(client, configuration, cancellationToken);
        return new LogSourceMetadata
        {
            Description = $"{containers.Count} container(s) in namespace {configuration.Get(KubernetesSettings.Namespace)}",
            Properties = containers.Take(50).ToDictionary(c => $"{c.Pod}/{c.Container}", c => $"node {c.Node}, {c.Restarts} restart(s)"),
        };
    }

    public async Task<IReadOnlyList<SettingOption>> DiscoverAsync(string settingKey, LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        using var client = await ConnectAsync(configuration, cancellationToken);
        if (settingKey == KubernetesSettings.Namespace)
        {
            using var document = await GetAsync(client, "api/v1/namespaces?limit=500", cancellationToken);
            return Items(document).Select(i => i.GetProperty("metadata").GetProperty("name").GetString()!).Order(StringComparer.Ordinal).Select(n => new SettingOption(n, n)).ToList();
        }

        if (settingKey == KubernetesSettings.Pods)
        {
            return (await ListAsync(client, configuration.With(KubernetesSettings.Pods, null).With(KubernetesSettings.Container, null), cancellationToken))
                .GroupBy(c => c.Pod).Select(g => new SettingOption(g.Key, g.Key, $"{string.Join(", ", g.Select(c => c.Container))} · node {g.First().Node}")).ToList();
        }

        return [];
    }

    public Task<IReadOnlyList<DiscoveredColumn>> DiscoverColumnsAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DiscoveredColumn>>([]);

    public async IAsyncEnumerable<LogEntry> QueryAsync(
        string sourceId, LogSourceConfiguration configuration, LogQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var client = await ConnectAsync(configuration, cancellationToken);
        var containers = await ListAsync(client, configuration, cancellationToken);
        if (containers.Count > MaxStreams)
        {
            throw new LogSourceException(SourceErrorCategory.UnsupportedQuery, $"{containers.Count} containers match, at most {MaxStreams} can be read at once. Use a narrower label selector.");
        }

        // The API only knows a start time, and it means the time the line was received.
        var verify = LocalQueryFilter.Compile(new LogQuery { From = query.From, To = query.To });
        var emitted = 0;
        foreach (var container in containers)
        {
            foreach (var previous in container.Restarts > 0 && configuration.GetBool(KubernetesSettings.Previous, true) ? new[] { true, false } : [false])
            {
                var reader = CreateReader(sourceId, container, previous);
                await foreach (var (text, timestamp) in ReadAsync(client, container, previous, query.From, tail: null, follow: false, cancellationToken))
                {
                    if (query.To is { } to && timestamp > to)
                    {
                        break;
                    }

                    if (reader.Push(text, timestamp, string.Empty) is { } entry && verify.Matches(entry))
                    {
                        yield return entry;
                        if (++emitted >= query.MaxResults)
                        {
                            yield break;
                        }
                    }
                }

                foreach (var entry in reader.Flush().Where(verify.Matches))
                {
                    yield return entry;
                    emitted++;
                }
            }
        }
    }

    public async IAsyncEnumerable<TailEvent> TailAsync(
        string sourceId, LogSourceConfiguration configuration, TailOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var client = await ConnectAsync(configuration, cancellationToken);
        var containers = await ListAsync(client, configuration, cancellationToken);
        if (containers.Count is 0 or > MaxStreams)
        {
            throw new LogSourceException(SourceErrorCategory.Configuration, containers.Count == 0 ? "No pod matches." : $"{containers.Count} containers match, at most {MaxStreams} can be followed at once.");
        }

        var inputs = containers.Select(container => new Func<ChannelWriter<TailEvent>, CancellationToken, Task>(async (writer, stop) =>
        {
            var name = $"{container.Pod}/{container.Container}";
            try
            {
                var reader = CreateReader(sourceId, container, previous: false);
                await foreach (var (text, timestamp) in ReadAsync(client, container, previous: false, since: null, options.InitialLines, follow: true, stop))
                {
                    await writer.WriteAsync(new TailRecord(reader.Single(text, timestamp, string.Empty)), stop);
                }

                await writer.WriteAsync(new TailNotice(sourceId, $"The log stream of {name} ended.", TailNoticeKind.Info), stop);
            }
            catch (Exception ex) when (ex is LogSourceException or IOException or HttpRequestException)
            {
                // One container that is starting or gone must not end the view of the others.
                logger.LogInformation(ex, "Kubernetes log stream failed");
                await writer.WriteAsync(new TailNotice(sourceId, $"The log stream of {name} failed: {ex.Message}", TailNoticeKind.Info), stop);
            }
        }));
        await foreach (var item in TailStreams.MergeAsync(inputs, cancellationToken))
        {
            yield return item;
        }
    }

    private Task<HttpSourceClient> ConnectAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        ValidateConfiguration(configuration) is { Count: > 0 } errors
            ? throw new LogSourceException(SourceErrorCategory.Configuration, string.Join(" ", errors))
            : HttpSourceClient.CreateAsync(configuration, secrets, handlers, Kind, null, cancellationToken);

    private static async Task<List<PodContainer>> ListAsync(HttpSourceClient client, LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var wanted = ConnectorSettingValues.SplitList(configuration.Get(KubernetesSettings.Pods));
        var only = configuration.Get(KubernetesSettings.Container);
        var ns = configuration.Get(KubernetesSettings.Namespace)!;
        var result = new List<PodContainer>();
        string? next = null;
        do
        {
            var url = $"api/v1/namespaces/{Uri.EscapeDataString(ns)}/pods?limit=500" +
                      (configuration.Get(KubernetesSettings.Selector) is { } selector ? $"&labelSelector={Uri.EscapeDataString(selector)}" : string.Empty) +
                      (next is null ? string.Empty : $"&continue={Uri.EscapeDataString(next)}");
            using var document = await GetAsync(client, url, cancellationToken);
            foreach (var pod in Items(document))
            {
                var metadata = pod.GetProperty("metadata");
                var name = metadata.GetProperty("name").GetString()!;
                if (wanted.Count > 0 && !wanted.Contains(name))
                {
                    continue;
                }

                var labels = metadata.TryGetProperty("labels", out var l) ? l.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? string.Empty) : [];
                var restarts = pod.TryGetProperty("status", out var status) && status.TryGetProperty("containerStatuses", out var statuses)
                    ? statuses.EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!, s => s.TryGetProperty("restartCount", out var c) ? c.GetInt32() : 0)
                    : [];
                var spec = pod.GetProperty("spec");
                var node = spec.TryGetProperty("nodeName", out var n) ? n.GetString() ?? "unknown" : "unknown";
                result.AddRange(spec.GetProperty("containers").EnumerateArray().Select(c => c.GetProperty("name").GetString()!).Where(c => only is null || c == only)
                    .Select(c => new PodContainer(name, ns, c, node, labels, restarts.GetValueOrDefault(c))));
            }

            next = document.RootElement.TryGetProperty("metadata", out var list) && list.TryGetProperty("continue", out var token) && token.GetString() is { Length: > 0 } t ? t : null;
        }
        while (next is not null);

        return result;
    }

    private static async Task<JsonDocument> GetAsync(HttpSourceClient client, string url, CancellationToken cancellationToken)
    {
        using var response = await client.SendAsync(HttpMethod.Get, url, null, cancellationToken);
        try
        {
            return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        }
        catch (JsonException ex)
        {
            throw new LogSourceException(SourceErrorCategory.Configuration, "The answer is not from a Kubernetes API server. Check the URL.", inner: ex);
        }
    }

    private static IEnumerable<JsonElement> Items(JsonDocument document) =>
        document.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array ? items.EnumerateArray() : [];

    private static async IAsyncEnumerable<(string Text, DateTimeOffset? Time)> ReadAsync(
        HttpSourceClient client, PodContainer container, bool previous, DateTimeOffset? since, int? tail, bool follow, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var url = new StringBuilder($"api/v1/namespaces/{Uri.EscapeDataString(container.Namespace)}/pods/{Uri.EscapeDataString(container.Pod)}/log?container={Uri.EscapeDataString(container.Container)}&timestamps=true");
        url.Append(previous ? "&previous=true" : string.Empty).Append(follow ? "&follow=true" : string.Empty);
        if (since is { } from)
        {
            url.Append("&sinceTime=").Append(Uri.EscapeDataString(from.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));
        }

        if (tail is { } lines)
        {
            url.Append(CultureInfo.InvariantCulture, $"&tailLines={lines}");
        }

        using var response = await client.SendAsync(HttpMethod.Get, url.ToString(), null, cancellationToken, HttpCompletionOption.ResponseHeadersRead);
        using var reader = new LineReader(await response.Content.ReadAsStreamAsync(cancellationToken), Encoding.UTF8, MaxLineChars);
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            var separator = line.IndexOf(' ');
            yield return separator > 0 && DateTimeOffset.TryParse(line.AsSpan(0, separator), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var stamp)
                ? (line[(separator + 1)..], stamp)
                : (line, null);
        }
    }

    private ContainerLogReader CreateReader(string sourceId, PodContainer c, bool previous) => new(new ContainerOrigin(
        sourceId, $"{c.Pod}/{c.Container}", $"k8s:{c.Namespace}/{c.Pod}/{c.Container}{(previous ? ":previous" : string.Empty)}",
        c.Labels.GetValueOrDefault("app.kubernetes.io/name") ?? c.Labels.GetValueOrDefault("app") ?? c.Container, c.Node,
        new Dictionary<string, object?>
        {
            ["k8s.namespace.name"] = c.Namespace, ["k8s.pod.name"] = c.Pod, ["k8s.container.name"] = c.Container, ["k8s.node.name"] = c.Node, ["k8s.pod.labels"] = string.Join(",", c.Labels.Select(l => $"{l.Key}={l.Value}")),
        }, time.GetUtcNow()));
}
