using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Search;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Common;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Remote;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Loki;

public static class LokiSettings
{
    public const string ProviderId = "loki";
    public const string TenantId = "tenantId";
    public const string Selector = "selector";
    public const string PageSize = "pageSize";
}

/// <summary>
/// Grafana Loki connector (FR-026..033): label discovery, LogQL range queries with backward pagination, and live
/// tail over the WebSocket tail endpoint. A tail session is a live view, never a complete history.
/// </summary>
public sealed class LokiLogConnector(
    ISecretStore secrets,
    IHttpHandlerProvider handlers,
    TimeProvider time,
    ILogger<LokiLogConnector> logger) : ILiveTailConnector, IConfigurableConnector, IConnectorDiscovery
{
    /// <summary>Loki refuses requests for more lines unless its own limit was raised.</summary>
    private const int MaxLimit = 5000;

    private static readonly string[] PreferredLabels = ["service_name", "app", "application", "job", "container", "namespace", "service", "host"];

    public string ProviderId => LokiSettings.ProviderId;

    public string DisplayName => "Grafana Loki";

    public LogSourceType SourceType => LogSourceType.Loki;

    public LogSourceCapabilities Capabilities { get; } = new()
    {
        SupportsLiveTail = true,
        SupportsPagination = true,
        SupportsIdentifierSearch = true,
        SupportsFullTextSearch = true,
        SupportsTimeFiltering = true,
        SupportsFieldDiscovery = true,
        DefaultLookback = TimeSpan.FromHours(24),
    };

    public string? SecurityNotice => null;

    public IReadOnlyList<SettingDescriptor> Settings { get; } =
    [
        .. HttpSourceSettings.Connection("https://loki.example.com", includeApiKey: false),
        new SettingDescriptor
        {
            Key = LokiSettings.TenantId, Label = "Tenant (X-Scope-OrgID)", Group = "Connection",
            Help = "Only for multi-tenant Loki. Leave empty otherwise.",
        },
        new SettingDescriptor
        {
            Key = LokiSettings.Selector, Label = "Stream selector", Required = true, Discoverable = true, Group = "Query",
            Placeholder = "{service_name=\"orders-api\"}",
            Help = "LogQL stream selector used by searches and live tail. Use Browse to pick from the labels on the server.",
        },
        new SettingDescriptor
        {
            Key = LokiSettings.PageSize, Label = "Lines per request", Kind = SettingKind.Number, DefaultValue = "1000", Group = "Query",
            Help = "Loki returns results in pages of this size (the server limit is usually 5000).",
        },
    ];

    public LogSourceConfiguration CreateDefaultConfiguration() => LogSourceConfiguration.From(
        (HttpSourceSettings.BaseUrl, "http://localhost:3100"),
        (HttpSourceSettings.AuthMode, HttpSourceSettings.AuthNone),
        (LokiSettings.PageSize, "1000"));

    public IReadOnlyList<string> ValidateConfiguration(LogSourceConfiguration configuration)
    {
        var errors = new List<string>();
        HttpSourceSettings.Validate(configuration, errors);
        if (!LokiQueryTranslator.IsSelector(configuration.Get(LokiSettings.Selector)))
        {
            errors.Add("A stream selector such as {app=\"orders\"} is required.");
        }

        return errors;
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var client = await CreateClientAsync(configuration, cancellationToken);
            var labels = await GetLabelsAsync(client, cancellationToken);
            var version = await TryGetVersionAsync(client, cancellationToken);
            return ConnectionTestResult.Ok(
                $"Connected{(version is null ? string.Empty : $" to Loki {version}")}. {labels.Count} label(s) seen in the last 24 hours.",
                stopwatch.Elapsed);
        }
        catch (LogSourceException ex)
        {
            return ConnectionTestResult.Failed(ex.Message, stopwatch.Elapsed);
        }
    }

    public async Task<LogSourceMetadata> GetMetadataAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        using var client = await CreateClientAsync(configuration, cancellationToken);
        var labels = await GetLabelsAsync(client, cancellationToken);
        var version = await TryGetVersionAsync(client, cancellationToken);
        return new LogSourceMetadata
        {
            Description = configuration.Get(LokiSettings.Selector),
            Fields = labels.Select(l => new SourceField(l, "label")).ToList(),
            Properties = new Dictionary<string, string>
            {
                ["Server"] = version is null ? "Loki" : $"Loki {version}",
                ["Labels"] = labels.Count == 0 ? "None in the last 24 hours" : string.Join(", ", labels),
                ["Search semantics"] = "Text and identifier searches run as LogQL line filters; every returned line is re-checked locally.",
                ["Live tail"] = "WebSocket tail endpoint. A live view only, not a complete history.",
            },
        };
    }

    public async Task<IReadOnlyList<SettingOption>> DiscoverAsync(string settingKey, LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        if (settingKey != LokiSettings.Selector)
        {
            return [];
        }

        using var client = await CreateClientAsync(configuration, cancellationToken);
        var labels = await GetLabelsAsync(client, cancellationToken);
        var options = new List<SettingOption>();
        foreach (var label in PreferredLabels.Where(labels.Contains).Concat(labels.Except(PreferredLabels).Take(5)))
        {
            var values = await GetStringArrayAsync(client, $"loki/api/v1/label/{Uri.EscapeDataString(label)}/values?{RecentRange()}", cancellationToken);
            options.AddRange(values.Take(100).Select(v =>
                new SettingOption($"{{{label}={LokiQueryTranslator.Quote(v)}}}", $"{label} = {v}")));
            if (options.Count >= 300)
            {
                break;
            }
        }

        return options;
    }

    public Task<IReadOnlyList<DiscoveredColumn>> DiscoverColumnsAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DiscoveredColumn>>([]);

    public async IAsyncEnumerable<LogEntry> QueryAsync(
        string sourceId,
        LogSourceConfiguration configuration,
        LogQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var selector = configuration.Get(LokiSettings.Selector) ?? string.Empty;
        var logQl = LokiQueryTranslator.Translate(selector, query);
        var verify = LocalQueryFilter.Compile(new LogQuery
        {
            SearchText = query.SearchText,
            CaseSensitive = query.CaseSensitive,
            SearchMode = query.SearchMode,
            CorrelationValue = query.CorrelationValue,
        });

        var pageSize = Math.Clamp(configuration.GetInt(LokiSettings.PageSize, 1000), 1, MaxLimit);
        var start = LokiQueryTranslator.ToUnixNanoseconds(query.From ?? time.GetUtcNow().AddHours(-24));
        var end = LokiQueryTranslator.ToUnixNanoseconds(query.To ?? time.GetUtcNow()) + 1;
        var context = CreateContext(sourceId);
        using var client = await CreateClientAsync(configuration, cancellationToken);

        var boundaryKeys = new HashSet<string>(StringComparer.Ordinal);
        long boundary = long.MaxValue;
        var emitted = 0;
        while (emitted < query.MaxResults && end > start)
        {
            // The next request starts at the boundary again, so it must have room for the entries that are already known.
            var limit = Math.Min(pageSize + boundaryKeys.Count, MaxLimit);
            var url = $"loki/api/v1/query_range?query={Uri.EscapeDataString(logQl)}&start={start}&end={end}" +
                      $"&limit={limit}&direction=backward";
            var page = await ReadPageAsync(client, url, cancellationToken);
            if (page.Count == 0)
            {
                yield break;
            }

            var fresh = 0;
            long oldest = long.MaxValue;
            var oldestKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in page)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Entries at the page boundary are returned again by the next request: skip the ones already seen.
                if (item.Nanoseconds == boundary && boundaryKeys.Contains(item.Key))
                {
                    continue;
                }

                fresh++;
                if (item.Nanoseconds < oldest)
                {
                    oldest = item.Nanoseconds;
                    oldestKeys.Clear();
                }

                if (item.Nanoseconds == oldest)
                {
                    oldestKeys.Add(item.Key);
                }

                var entry = ToEntry(item, context);
                if (verify.Matches(entry))
                {
                    emitted++;
                    yield return entry;
                }
            }

            if (page.Count < limit)
            {
                yield break;
            }

            if (fresh == 0)
            {
                // Loki can only page by time. Stopping without a word would hide every older record.
                throw new LogSourceException(SourceErrorCategory.UnsupportedQuery,
                    $"More than {MaxLimit:N0} lines have the time {LokiQueryTranslator.FromUnixNanoseconds(boundary):O}, and Loki does not deliver more for one moment. Use a narrower stream selector.");
            }

            if (oldest == boundary)
            {
                boundaryKeys.UnionWith(oldestKeys);
            }
            else
            {
                boundary = oldest;
                boundaryKeys = oldestKeys;
            }

            end = oldest + 1;
        }
    }

    public async IAsyncEnumerable<TailEvent> TailAsync(
        string sourceId,
        LogSourceConfiguration configuration,
        TailOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var selector = configuration.Get(LokiSettings.Selector)
                       ?? throw new LogSourceException(SourceErrorCategory.Configuration, "A stream selector is required for live tail.");
        using var client = await CreateClientAsync(configuration, cancellationToken);
        var builder = new UriBuilder(new Uri(client.BaseUri, "loki/api/v1/tail"))
        {
            Scheme = client.BaseUri.Scheme == Uri.UriSchemeHttps ? "wss" : "ws",
            Query = $"query={Uri.EscapeDataString(selector)}&limit={Math.Clamp(options.InitialLines, 1, 5000)}" +
                    $"&start={LokiQueryTranslator.ToUnixNanoseconds(time.GetUtcNow().AddHours(-1))}",
        };

        using var socket = new ClientWebSocket();
        if (client.Authorization is { } authorization)
        {
            socket.Options.SetRequestHeader("Authorization", authorization.ToString());
        }

        foreach (var (name, value) in client.Headers)
        {
            socket.Options.SetRequestHeader(name, value);
        }

        if (configuration.GetBool(HttpSourceSettings.AllowInvalidCertificate))
        {
            socket.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        }

        try
        {
            await socket.ConnectAsync(builder.Uri, cancellationToken);
        }
        catch (WebSocketException ex)
        {
            throw new LogSourceException(SourceErrorCategory.Connection, $"Could not open the Loki tail stream: {ex.Message}", isRetryable: true, ex);
        }

        yield return new TailNotice(sourceId, "Following Loki in real time. Lines can be dropped by the server under load; this is not a complete history.", TailNoticeKind.Info);

        var context = CreateContext(sourceId);
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await socket.ReceiveAsync(buffer, cancellationToken);
            }
            catch (WebSocketException ex)
            {
                throw new LogSourceException(SourceErrorCategory.Connection, $"The Loki tail stream was interrupted: {ex.Message}", isRetryable: true, ex);
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                yield return new TailNotice(sourceId, $"Loki closed the tail stream: {result.CloseStatusDescription}", TailNoticeKind.Info);
                yield break;
            }

            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
            {
                continue;
            }

            var (items, dropped) = ParseTailMessage(message.ToArray());
            message.SetLength(0);
            if (dropped > 0)
            {
                yield return new TailNotice(sourceId, $"Loki dropped {dropped:N0} line(s) because the stream was too fast.", TailNoticeKind.Info);
            }

            foreach (var item in items.OrderBy(i => i.Nanoseconds))
            {
                yield return new TailRecord(ToEntry(item, context));
            }
        }
    }

    internal sealed record LokiLine(long Nanoseconds, string Line, IReadOnlyDictionary<string, string> Labels, IReadOnlyDictionary<string, string>? Metadata, string Key);

    /// <summary>Parses a query_range response into lines, newest first.</summary>
    internal static List<LokiLine> ParseStreams(JsonElement result)
    {
        var lines = new List<LokiLine>();
        if (result.ValueKind != JsonValueKind.Array)
        {
            return lines;
        }

        foreach (var stream in result.EnumerateArray())
        {
            var labels = ReadStringMap(stream.TryGetProperty("stream", out var s) ? s : default);
            var streamKey = string.Join(',', labels.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
            if (!stream.TryGetProperty("values", out var values))
            {
                continue;
            }

            foreach (var value in values.EnumerateArray())
            {
                if (value.GetArrayLength() < 2 ||
                    !long.TryParse(value[0].GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ns))
                {
                    continue;
                }

                var line = value[1].GetString() ?? string.Empty;
                var metadata = value.GetArrayLength() > 2 ? ReadStringMap(value[2]) : null;
                lines.Add(new LokiLine(ns, line, labels, metadata, $"{streamKey}\u0001{line}"));
            }
        }

        lines.Sort((a, b) => b.Nanoseconds.CompareTo(a.Nanoseconds));
        return lines;
    }

    internal static LogEntry ToEntry(LokiLine item, ParseContext context)
    {
        var timestamp = LokiQueryTranslator.FromUnixNanoseconds(item.Nanoseconds);
        var resource = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in item.Labels)
        {
            resource[key] = value;
        }

        var labelContext = new ParseContext
        {
            SourceId = context.SourceId,
            InputIndex = 0,
            InputName = "loki",
            Resource = resource,
            AssumeUtcForUnzoned = true,
            ObservedAt = context.ObservedAt,
        };

        Dictionary<string, object?>? extra = null;
        if (item.Metadata is { Count: > 0 })
        {
            extra = item.Metadata.ToDictionary(p => p.Key, p => (object?)p.Value, StringComparer.OrdinalIgnoreCase);
        }

        // The id is kept in bookmarks, so it must be the same every time the application runs.
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(item.Key)).AsSpan(0, 8));
        var entry = TextRecordNormalizer.Normalize(
            [item.Line], timestamp, $"loki:{item.Nanoseconds}:{hash}", item.Nanoseconds.ToString(CultureInfo.InvariantCulture), labelContext, extra);

        string? Label(params string[] keys)
        {
            foreach (var key in keys)
            {
                if (item.Labels.TryGetValue(key, out var v) || (item.Metadata?.TryGetValue(key, out v) ?? false))
                {
                    return v;
                }
            }

            return null;
        }

        var severityText = entry.SeverityText ?? Label("level", "detected_level", "severity", "lvl");
        return entry with
        {
            ServiceName = entry.ServiceName ?? Label("service_name", "service", "app", "application", "job", "container"),
            HostName = entry.HostName ?? Label("host", "hostname", "node", "instance", "pod"),
            Environment = entry.Environment ?? Label("env", "environment", "namespace"),
            TraceId = entry.TraceId ?? Label("trace_id", "traceID", "traceId"),
            SpanId = entry.SpanId ?? Label("span_id", "spanID", "spanId"),
            SeverityText = severityText,
            SeverityNumber = entry.SeverityNumber ?? SeverityMapper.NumberFromText(severityText),
        };
    }

    private static (List<LokiLine> Items, int Dropped) ParseTailMessage(byte[] payload)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        var items = root.TryGetProperty("streams", out var streams) ? ParseStreams(streams) : [];
        var dropped = root.TryGetProperty("dropped_entries", out var d) && d.ValueKind == JsonValueKind.Array ? d.GetArrayLength() : 0;
        return (items, dropped);
    }

    private static async Task<List<LokiLine>> ReadPageAsync(HttpSourceClient client, string url, CancellationToken cancellationToken)
    {
        using var response = await client.SendAsync(HttpMethod.Get, url, null, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var data = document.RootElement.GetProperty("data");
        var resultType = data.TryGetProperty("resultType", out var rt) ? rt.GetString() : "streams";
        if (resultType != "streams")
        {
            throw new LogSourceException(SourceErrorCategory.UnsupportedQuery,
                $"The LogQL query returned '{resultType}' data. Only log queries (not metric queries) can be shown as records.");
        }

        return ParseStreams(data.GetProperty("result"));
    }

    private async Task<HttpSourceClient> CreateClientAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var extra = configuration.Get(LokiSettings.TenantId) is { } tenant ? new[] { ("X-Scope-OrgID", tenant) } : null;
        return await HttpSourceClient.CreateAsync(configuration, secrets, handlers, "Loki", extra, cancellationToken);
    }

    private async Task<IReadOnlyList<string>> GetLabelsAsync(HttpSourceClient client, CancellationToken cancellationToken) =>
        (await GetStringArrayAsync(client, $"loki/api/v1/labels?{RecentRange()}", cancellationToken))
        .Where(l => l != "__name__").Order(StringComparer.Ordinal).ToList();

    private static async Task<IReadOnlyList<string>> GetStringArrayAsync(HttpSourceClient client, string url, CancellationToken cancellationToken)
    {
        using var response = await client.SendAsync(HttpMethod.Get, url, null, cancellationToken);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
            ? data.EnumerateArray().Select(e => e.GetString()).OfType<string>().ToList()
            : [];
    }

    private async Task<string?> TryGetVersionAsync(HttpSourceClient client, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.SendAsync(HttpMethod.Get, "loki/api/v1/status/buildinfo", null, cancellationToken, allowNotFound: true);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return document.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
        }
        catch (Exception ex) when (ex is LogSourceException or JsonException)
        {
            logger.LogDebug(ex, "Loki build info unavailable");
            return null;
        }
    }

    private string RecentRange()
    {
        var now = time.GetUtcNow();
        return $"start={LokiQueryTranslator.ToUnixNanoseconds(now.AddHours(-24))}&end={LokiQueryTranslator.ToUnixNanoseconds(now)}";
    }

    private ParseContext CreateContext(string sourceId) => new()
    {
        SourceId = sourceId,
        InputIndex = 0,
        InputName = "loki",
        Resource = LogEntry.EmptyFields,
        AssumeUtcForUnzoned = true,
        ObservedAt = time.GetUtcNow(),
    };

    private static Dictionary<string, string> ReadStringMap(JsonElement element)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                map[property.Name] = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString()! : property.Value.GetRawText();
            }
        }

        return map;
    }
}
