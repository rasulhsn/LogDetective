using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LogDetective.Application.Common;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Infrastructure.Common;

namespace LogDetective.Infrastructure.Elasticsearch;

public sealed record ElasticsearchSearchOptions
{
    public required string TimestampField { get; init; }

    public string? LevelField { get; init; }

    public int PageSize { get; init; } = 1000;

    public string? PitId { get; init; }

    public JsonArray? SearchAfter { get; init; }
}

/// <summary>
/// Builds Query DSL search bodies (section 12.3). Text and identifier conditions are full-text pre-filters; the
/// connector re-checks each hit locally, so a search means the same thing for every source.
/// </summary>
public static class ElasticsearchQueryBuilder
{
    public static string Build(LogQuery query, ElasticsearchSearchOptions options)
    {
        var filter = new JsonArray();
        var must = new JsonArray();

        if (query.From is not null || query.To is not null)
        {
            var range = new JsonObject { ["format"] = "strict_date_optional_time" };
            if (query.From is { } from)
            {
                range["gte"] = from.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            }

            if (query.To is { } to)
            {
                range["lte"] = to.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            }

            filter.Add(new JsonObject { ["range"] = new JsonObject { [options.TimestampField] = range } });
        }

        if (options.LevelField is { } levelField && query.Severities.Count > 0 && !query.Severities.Contains(LogSeverity.Unknown))
        {
            var values = new JsonArray();
            foreach (var token in query.Severities.SelectMany(SeverityMapper.TokensFor).SelectMany(Spellings).Distinct(StringComparer.Ordinal))
            {
                values.Add(token);
            }

            filter.Add(new JsonObject { ["terms"] = new JsonObject { [levelField] = values } });
        }

        if (!string.IsNullOrEmpty(query.SearchText))
        {
            must.Add(Phrase(query.SearchText));
        }

        if (!string.IsNullOrWhiteSpace(query.CorrelationValue))
        {
            // Keyword fields are case-sensitive and GUIDs may be stored with or without dashes: try every spelling.
            var any = new JsonArray();
            foreach (var variant in IdentifierVariants.ForCaseSensitive(query.CorrelationValue))
            {
                any.Add(Phrase(variant));
            }

            must.Add(new JsonObject { ["bool"] = new JsonObject { ["should"] = any, ["minimum_should_match"] = 1 } });
        }

        if (!string.IsNullOrWhiteSpace(query.NativeQuery))
        {
            must.Add(ParseNative(query.NativeQuery));
        }

        var body = new JsonObject
        {
            ["size"] = options.PageSize,
            ["track_total_hits"] = false,
            ["query"] = new JsonObject { ["bool"] = new JsonObject { ["filter"] = filter, ["must"] = must } },
        };

        var sort = new JsonArray
        {
            new JsonObject { [options.TimestampField] = new JsonObject { ["order"] = "desc", ["unmapped_type"] = "date" } },
        };
        if (options.PitId is not null)
        {
            // Tie-breaker that makes PIT pagination exact (FR-038).
            sort.Add(new JsonObject { ["_shard_doc"] = "desc" });
            body["pit"] = new JsonObject { ["id"] = options.PitId, ["keep_alive"] = "2m" };
        }

        body["sort"] = sort;
        if (options.SearchAfter is not null)
        {
            body["search_after"] = options.SearchAfter.DeepClone();
        }

        return body.ToJsonString();
    }

    /// <summary>A phrase query across all fields, tolerant of fields where text does not apply.</summary>
    private static JsonObject Phrase(string text) => new()
    {
        ["query_string"] = new JsonObject
        {
            ["query"] = "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"",
            ["lenient"] = true,
        },
    };

    private static JsonNode ParseNative(string native)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(native);
        }
        catch (JsonException ex)
        {
            throw new LogSourceException(SourceErrorCategory.QuerySyntax, $"The Query DSL is not valid JSON: {ex.Message}");
        }

        if (node is not JsonObject obj)
        {
            throw new LogSourceException(SourceErrorCategory.QuerySyntax, "The Query DSL must be a JSON object, for example {\"match\": {\"message\": \"timeout\"}}.");
        }

        // Accept both a full search body ({"query": {...}}) and a bare query clause.
        return obj.TryGetPropertyValue("query", out var inner) && inner is not null ? inner.DeepClone() : obj.DeepClone();
    }

    private static IEnumerable<string> Spellings(string token)
    {
        yield return token;
        yield return token.ToUpperInvariant();
        yield return char.ToUpperInvariant(token[0]) + token[1..];
    }
}
