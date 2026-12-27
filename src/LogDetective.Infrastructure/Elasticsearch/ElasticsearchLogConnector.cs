using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Search;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Remote;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Elasticsearch;

public static class ElasticsearchSettings
{
    public const string ProviderId = "elasticsearch";
    public const string Index = "index";
    public const string TimestampField = "timestampField";
    public const string LevelField = "levelField";
    public const string PageSize = "pageSize";
    public const string UsePit = "usePit";
}

/// <summary>
/// Elasticsearch / OpenSearch connector (FR-034..039): index and field discovery, Query DSL, and deep pagination with
/// <c>search_after</c> over a point-in-time when the cluster supports it. PITs are always closed afterwards.
/// </summary>
public sealed class ElasticsearchLogConnector(
    ISecretStore secrets,
    IHttpHandlerProvider handlers,
    TimeProvider time,
    ILogger<ElasticsearchLogConnector> logger) : ILogSourceConnector, IConfigurableConnector, IConnectorDiscovery
{
    /// <summary>The most documents that a server returns at once unless its settings were changed.</summary>
    private const int MaxPageSize = 10_000;

    public string ProviderId => ElasticsearchSettings.ProviderId;

    public string DisplayName => "Elasticsearch / OpenSearch";

    public LogSourceType SourceType => LogSourceType.Elasticsearch;

    public LogSourceCapabilities Capabilities { get; } = new()
    {
        SupportsPagination = true,
        SupportsIdentifierSearch = true,
        SupportsFullTextSearch = true,
        SupportsTimeFiltering = true,
        SupportsSeverityFiltering = true,
        SupportsFieldDiscovery = true,
        SupportsStableOrdering = true,
        DefaultLookback = TimeSpan.FromHours(24),
    };

    public string? SecurityNotice => null;

    public IReadOnlyList<SettingDescriptor> Settings { get; } =
    [
        .. HttpSourceSettings.Connection("https://elastic.example.com:9200", includeApiKey: true),
        new SettingDescriptor
        {
            Key = ElasticsearchSettings.Index, Label = "Index, data stream or pattern", Required = true, Discoverable = true, Group = "Query",
            Placeholder = "logs-*", Help = "Comma-separated names and wildcards are allowed.",
        },
        new SettingDescriptor
        {
            Key = ElasticsearchSettings.TimestampField, Label = "Timestamp field", DefaultValue = "@timestamp", Discoverable = true, Group = "Query",
        },
        new SettingDescriptor
        {
            Key = ElasticsearchSettings.LevelField, Label = "Level field (keyword)", Discoverable = true, Group = "Query",
            Placeholder = "log.level", Help = "Optional. When set, level filters run in Elasticsearch; otherwise they run on this machine.",
        },
        new SettingDescriptor
        {
            Key = ElasticsearchSettings.PageSize, Label = "Documents per request", Kind = SettingKind.Number, DefaultValue = "1000", Group = "Query",
        },
        new SettingDescriptor
        {
            Key = ElasticsearchSettings.UsePit, Label = "Use point-in-time for consistent paging", Kind = SettingKind.Boolean, DefaultValue = "true", Group = "Query",
            Help = "Requires Elasticsearch 7.10 or later. Falls back to plain search_after when unavailable.",
        },
    ];

    public LogSourceConfiguration CreateDefaultConfiguration() => LogSourceConfiguration.From(
        (HttpSourceSettings.BaseUrl, "https://localhost:9200"),
        (HttpSourceSettings.AuthMode, HttpSourceSettings.AuthNone),
        (ElasticsearchSettings.Index, "logs-*"),
        (ElasticsearchSettings.TimestampField, "@timestamp"),
        (ElasticsearchSettings.PageSize, "1000"),
        (ElasticsearchSettings.UsePit, "true"));

    public IReadOnlyList<string> ValidateConfiguration(LogSourceConfiguration configuration)
    {
        var errors = new List<string>();
        HttpSourceSettings.Validate(configuration, errors);
        if (configuration.Get(ElasticsearchSettings.Index) is not { } index)
        {
            errors.Add("An index, data stream or pattern is required.");
        }
        else if (index.Contains('/') || index.Contains('?') || index.Contains('#'))
        {
            errors.Add("The index name contains characters that are not allowed.");
        }

        return errors;
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var client = await CreateClientAsync(configuration, cancellationToken);
            var (product, version, cluster) = await GetServerInfoAsync(client, cancellationToken);
            var message = new StringBuilder($"Connected to {product} {version} (cluster '{cluster}').");
            if (configuration.Get(ElasticsearchSettings.Index) is { } index)
            {
                using var response = await client.SendAsync(HttpMethod.Get, $"{Uri.EscapeDataString(index)}/_count", null, cancellationToken);
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                message.Append(CultureInfo.InvariantCulture, $" '{index}' contains {doc.RootElement.GetProperty("count").GetInt64():N0} documents.");
            }

            return ConnectionTestResult.Ok(message.ToString(), stopwatch.Elapsed);
        }
        catch (LogSourceException ex)
        {
            return ConnectionTestResult.Failed(ex.Message, stopwatch.Elapsed);
        }
    }

    public async Task<LogSourceMetadata> GetMetadataAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        using var client = await CreateClientAsync(configuration, cancellationToken);
        var (product, version, _) = await GetServerInfoAsync(client, cancellationToken);
        var fields = await GetFieldsAsync(client, configuration.Get(ElasticsearchSettings.Index)!, cancellationToken);
        return new LogSourceMetadata
        {
            Description = configuration.Get(ElasticsearchSettings.Index),
            Fields = fields.Select(f => new SourceField(f.Name, f.Type)).ToList(),
            Properties = new Dictionary<string, string>
            {
                ["Server"] = $"{product} {version}",
                ["Fields"] = fields.Count.ToString(CultureInfo.InvariantCulture),
                ["Timestamp field"] = configuration.Get(ElasticsearchSettings.TimestampField) ?? "@timestamp",
                ["Level filtering"] = configuration.Get(ElasticsearchSettings.LevelField) is { } lf ? $"In Elasticsearch on '{lf}'" : "On this machine",
                ["Paging"] = configuration.GetBool(ElasticsearchSettings.UsePit, true) ? "Point-in-time + search_after" : "search_after",
            },
        };
    }

    public async Task<IReadOnlyList<SettingOption>> DiscoverAsync(string settingKey, LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        using var client = await CreateClientAsync(configuration, cancellationToken);
        switch (settingKey)
        {
            case ElasticsearchSettings.Index:
            {
                var options = new List<SettingOption>();
                using (var response = await client.SendAsync(HttpMethod.Get, "_data_stream", null, cancellationToken, allowNotFound: true))
                {
                    if (response.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                        if (doc.RootElement.TryGetProperty("data_streams", out var streams))
                        {
                            options.AddRange(streams.EnumerateArray()
                                .Select(s => s.GetProperty("name").GetString()!)
                                .Where(n => !n.StartsWith('.'))
                                .Select(n => new SettingOption(n, n, "data stream")));
                        }
                    }
                }

                using (var response = await client.SendAsync(HttpMethod.Get, "_cat/indices?format=json&h=index,docs.count,store.size&s=index", null, cancellationToken))
                {
                    using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                    foreach (var row in doc.RootElement.EnumerateArray())
                    {
                        var name = row.GetProperty("index").GetString()!;
                        if (name.StartsWith('.'))
                        {
                            continue;
                        }

                        var docs = row.TryGetProperty("docs.count", out var c) ? c.GetString() : null;
                        var size = row.TryGetProperty("store.size", out var s) ? s.GetString() : null;
                        options.Add(new SettingOption(name, name, $"{docs} docs, {size}"));
                    }
                }

                return options;
            }

            case ElasticsearchSettings.TimestampField or ElasticsearchSettings.LevelField:
            {
                var index = configuration.Get(ElasticsearchSettings.Index)
                            ?? throw new LogSourceException(SourceErrorCategory.Configuration, "Choose an index first.");
                var wanted = settingKey == ElasticsearchSettings.TimestampField ? new[] { "date", "date_nanos" } : ["keyword", "constant_keyword"];
                return (await GetFieldsAsync(client, index, cancellationToken))
                    .Where(f => wanted.Contains(f.Type))
                    .Select(f => new SettingOption(f.Name, f.Name, f.Type))
                    .ToList();
            }

            default:
                return [];
        }
    }

    public Task<IReadOnlyList<DiscoveredColumn>> DiscoverColumnsAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DiscoveredColumn>>([]);

    public async IAsyncEnumerable<LogEntry> QueryAsync(
        string sourceId,
        LogSourceConfiguration configuration,
        LogQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var index = configuration.Get(ElasticsearchSettings.Index)!;
        var timestampField = configuration.Get(ElasticsearchSettings.TimestampField) ?? "@timestamp";
        var pageSize = Math.Clamp(configuration.GetInt(ElasticsearchSettings.PageSize, 1000), 1, MaxPageSize);
        var verify = LocalQueryFilter.Compile(new LogQuery
        {
            SearchText = query.SearchText,
            CaseSensitive = query.CaseSensitive,
            SearchMode = query.SearchMode,
            CorrelationValue = query.CorrelationValue,
            Severities = query.Severities,
        });

        using var client = await CreateClientAsync(configuration, cancellationToken);
        string? pitId = configuration.GetBool(ElasticsearchSettings.UsePit, true)
            ? await TryOpenPitAsync(client, index, cancellationToken)
            : null;

        var context = new ParseContext
        {
            SourceId = sourceId,
            InputIndex = 0,
            InputName = index,
            AssumeUtcForUnzoned = true,
            ObservedAt = time.GetUtcNow(),
            Resource = LogEntry.EmptyFields,
        };

        try
        {
            JsonArray? searchAfter = null;
            var seenAtBoundary = new HashSet<string>(StringComparer.Ordinal);
            long? boundaryValue = null;
            var emitted = 0;
            while (emitted < query.MaxResults)
            {
                // Without a point-in-time the next page starts at the boundary again and needs room for the documents already known.
                var size = Math.Min(pageSize + seenAtBoundary.Count, MaxPageSize);
                var body = ElasticsearchQueryBuilder.Build(query, new ElasticsearchSearchOptions
                {
                    TimestampField = timestampField,
                    LevelField = configuration.Get(ElasticsearchSettings.LevelField),
                    PageSize = size,
                    PitId = pitId,
                    SearchAfter = searchAfter,
                });

                var path = pitId is null ? $"{Uri.EscapeDataString(index)}/_search" : "_search";
                using var response = await client.SendAsync(HttpMethod.Post, path, new StringContent(body, Encoding.UTF8, "application/json"), cancellationToken);
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                var root = document.RootElement;
                if (root.TryGetProperty("pit_id", out var newPit))
                {
                    pitId = newPit.GetString();
                }

                var hits = root.GetProperty("hits").GetProperty("hits");
                var count = hits.GetArrayLength();
                if (count == 0)
                {
                    yield break;
                }

                JsonElement lastSort = default;
                var fresh = 0;
                var pageIds = new List<(string Id, long? SortValue)>(count);
                foreach (var hit in hits.EnumerateArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var id = $"{hit.GetProperty("_index").GetString()}/{hit.GetProperty("_id").GetString()}";
                    lastSort = hit.GetProperty("sort");
                    if (pitId is null)
                    {
                        // Without a PIT, the boundary timestamp is read again: skip documents already returned.
                        if (seenAtBoundary.Contains(id))
                        {
                            continue;
                        }

                        pageIds.Add((id, lastSort[0].ValueKind == JsonValueKind.Number && lastSort[0].TryGetInt64(out var sv) ? sv : null));
                    }

                    fresh++;
                    var entry = ToEntry(hit, context, timestampField);
                    if (verify.Matches(entry))
                    {
                        emitted++;
                        yield return entry;
                    }
                }

                if (count < size)
                {
                    yield break;
                }

                if (pitId is not null)
                {
                    searchAfter = (JsonArray)JsonNode.Parse(lastSort.GetRawText())!;
                    continue;
                }

                // Stopping without a word would hide every older document.
                if (lastSort[0].ValueKind != JsonValueKind.Number || !lastSort[0].TryGetInt64(out var last))
                {
                    throw new LogSourceException(SourceErrorCategory.UnsupportedQuery,
                        $"Only the first {emitted:N0} matching documents could be read: '{timestampField}' is not a date field, so the server cannot continue from it.");
                }

                if (fresh == 0)
                {
                    throw new LogSourceException(SourceErrorCategory.UnsupportedQuery,
                        $"More than {MaxPageSize:N0} documents have the same time, and this server cannot deliver more for one moment. Narrow the search.");
                }

                if (boundaryValue != last)
                {
                    seenAtBoundary.Clear();
                    boundaryValue = last;
                }

                seenAtBoundary.UnionWith(pageIds.Where(p => p.SortValue == last).Select(p => p.Id));
                // Descending order: "after last + 1" means "at or before last", so documents sharing the boundary
                // timestamp are not lost; the ones already returned are skipped above.
                searchAfter = [JsonValue.Create(last + 1)];
            }
        }
        finally
        {
            if (pitId is not null)
            {
                await ClosePitAsync(client, pitId);
            }
        }
    }

    internal static LogEntry ToEntry(JsonElement hit, ParseContext context, string timestampField)
    {
        var index = hit.GetProperty("_index").GetString()!;
        var id = hit.GetProperty("_id").GetString()!;
        var source = hit.TryGetProperty("_source", out var s) ? s : default;
        var raw = source.ValueKind == JsonValueKind.Object ? source.GetRawText() : "{}";
        var hitContext = new ParseContext
        {
            SourceId = context.SourceId,
            InputIndex = 0,
            InputName = index,
            AssumeUtcForUnzoned = true,
            ObservedAt = context.ObservedAt,
            Resource = new Dictionary<string, object?> { ["elasticsearch.index"] = index },
        };

        var entry = source.ValueKind == JsonValueKind.Object
            ? JsonRecordNormalizer.Normalize(source, raw, $"es:{index}/{id}", $"{index}/{id}", hitContext)
            : new LogEntry { RecordId = $"es:{index}/{id}", OriginalRecordId = $"{index}/{id}", SourceId = context.SourceId, Body = string.Empty, RawRecord = raw };

        if (entry.Timestamp is null && source.ValueKind == JsonValueKind.Object && TryGetPath(source, timestampField, out var ts) &&
            TimestampParser.TryParse(ts, assumeUtc: true, out var parsed))
        {
            entry = entry with { Timestamp = parsed };
        }

        return entry;
    }

    private static bool TryGetPath(JsonElement source, string path, out JsonElement value)
    {
        if (source.TryGetProperty(path, out value))
        {
            return true;
        }

        value = source;
        foreach (var part in path.Split('.'))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out value))
            {
                return false;
            }
        }

        return true;
    }

    private async Task<string?> TryOpenPitAsync(HttpSourceClient client, string index, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.SendAsync(HttpMethod.Post, $"{Uri.EscapeDataString(index)}/_pit?keep_alive=2m", null, cancellationToken);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return doc.RootElement.GetProperty("id").GetString();
        }
        catch (LogSourceException ex) when (ex.Category is SourceErrorCategory.Configuration or SourceErrorCategory.QuerySyntax or SourceErrorCategory.Unknown)
        {
            logger.LogInformation("Point-in-time is not available ({Reason}); using search_after without PIT", ex.Category);
            return null;
        }
    }

    private async Task ClosePitAsync(HttpSourceClient client, string pitId)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var body = new JsonObject { ["id"] = pitId }.ToJsonString();
            using var _ = await client.SendAsync(HttpMethod.Delete, "_pit", new StringContent(body, Encoding.UTF8, "application/json"), cts.Token, allowNotFound: true);
        }
        catch (Exception ex) when (ex is LogSourceException or OperationCanceledException)
        {
            // The PIT expires on its own after keep_alive; failing to close it early is not an error for the user.
            logger.LogDebug(ex, "Could not close point-in-time");
        }
    }

    private static async Task<(string Product, string Version, string Cluster)> GetServerInfoAsync(HttpSourceClient client, CancellationToken cancellationToken)
    {
        using var response = await client.SendAsync(HttpMethod.Get, string.Empty, null, cancellationToken);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = doc.RootElement;
        var version = root.GetProperty("version");
        var product = version.TryGetProperty("distribution", out var d) && d.GetString() == "opensearch" ? "OpenSearch" : "Elasticsearch";
        return (product, version.GetProperty("number").GetString() ?? "?", root.TryGetProperty("cluster_name", out var c) ? c.GetString() ?? "?" : "?");
    }

    internal static async Task<IReadOnlyList<(string Name, string Type)>> GetFieldsAsync(HttpSourceClient client, string index, CancellationToken cancellationToken)
    {
        using var response = await client.SendAsync(HttpMethod.Get, $"{Uri.EscapeDataString(index)}/_mapping", null, cancellationToken);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var indexMapping in doc.RootElement.EnumerateObject())
        {
            if (indexMapping.Value.TryGetProperty("mappings", out var mappings) && mappings.TryGetProperty("properties", out var properties))
            {
                Flatten(properties, string.Empty, fields);
            }
        }

        return fields.Select(p => (p.Key, p.Value)).ToList();
    }

    private static void Flatten(JsonElement properties, string prefix, SortedDictionary<string, string> fields)
    {
        foreach (var property in properties.EnumerateObject())
        {
            var name = prefix + property.Name;
            if (property.Value.TryGetProperty("type", out var type))
            {
                fields.TryAdd(name, type.GetString() ?? "object");
            }

            if (property.Value.TryGetProperty("properties", out var nested))
            {
                Flatten(nested, name + ".", fields);
            }

            if (property.Value.TryGetProperty("fields", out var multi))
            {
                foreach (var sub in multi.EnumerateObject())
                {
                    if (sub.Value.TryGetProperty("type", out var subType))
                    {
                        fields.TryAdd($"{name}.{sub.Name}", subType.GetString() ?? "object");
                    }
                }
            }
        }
    }

    private Task<HttpSourceClient> CreateClientAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        HttpSourceClient.CreateAsync(configuration, secrets, handlers, "Elasticsearch", null, cancellationToken);
}
