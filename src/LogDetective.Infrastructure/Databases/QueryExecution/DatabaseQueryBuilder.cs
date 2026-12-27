using System.Globalization;
using System.Text;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Infrastructure.Common;
using LogDetective.Application.Sources;

namespace LogDetective.Infrastructure.Databases.QueryExecution;

/// <summary>Position after the last row of the previous page (keyset pagination, FR-022).</summary>
public sealed record KeysetCursor(object Timestamp, object Id);

public sealed record DatabaseQueryRequest
{
    public required DatabaseDialect Dialect { get; init; }

    /// <summary>Quoted table name, or a parenthesised custom query.</summary>
    public required string Source { get; init; }

    public required ColumnMapping Mapping { get; init; }

    /// <summary>Character columns of the source, searched by free text.</summary>
    public required IReadOnlyList<string> TextColumns { get; init; }

    public required TimestampStorage TimestampStorage { get; init; }

    public bool AssumeUtc { get; init; } = true;

    public required LogQuery Query { get; init; }

    public int Take { get; init; } = 1000;

    public KeysetCursor? After { get; init; }

    /// <summary>Rows to skip, used only when no unique id column is mapped.</summary>
    public long Skip { get; init; }

    public bool UsesKeyset => Mapping[ColumnMapping.RecordId] is not null;
}

public sealed record BuiltQuery(string Sql, IReadOnlyList<KeyValuePair<string, object>> Parameters);

/// <summary>
/// Builds parameterized SQL for one page (section 12.3, 21.3). Values never appear in the SQL text. Text, level and
/// identifier conditions are pre-filters; the connector re-checks every row locally.
/// </summary>
public static class DatabaseQueryBuilder
{
    public static BuiltQuery Build(DatabaseQueryRequest request)
    {
        var d = request.Dialect;
        var mapping = request.Mapping;
        var parameters = new List<KeyValuePair<string, object>>();
        var conditions = new List<string>();
        string Param(object value)
        {
            var name = "@p" + parameters.Count.ToString(CultureInfo.InvariantCulture);
            parameters.Add(new(name, value));
            return name;
        }

        var ts = d.Quote(mapping[ColumnMapping.Timestamp]!);
        var query = request.Query;
        if (request.TimestampStorage != TimestampStorage.Text)
        {
            if (query.From is { } from)
            {
                conditions.Add($"{ts} >= {Param(ToParameter(from, request))}");
            }

            if (query.To is { } to)
            {
                conditions.Add($"{ts} <= {Param(ToParameter(to, request))}");
            }
        }

        if (mapping[ColumnMapping.Severity] is { } severityColumn && query.Severities.Count > 0 &&
            !query.Severities.Contains(LogSeverity.Unknown))
        {
            var values = query.Severities.SelectMany(ValuesFor).Distinct(StringComparer.Ordinal).Select(v => Param(v));
            conditions.Add($"LOWER(LTRIM(RTRIM({d.AsText(d.Quote(severityColumn))}))) IN ({string.Join(", ", values)})");
        }

        if (!string.IsNullOrEmpty(query.SearchText) && query.SearchMode == SearchMode.Text && request.TextColumns.Count > 0)
        {
            var pattern = "%" + d.EscapeLike(query.CaseSensitive ? query.SearchText : query.SearchText.ToLowerInvariant()) + "%";
            var p = Param(pattern);
            var any = request.TextColumns.Select(c => query.CaseSensitive
                ? d.LikeMatchCase(d.AsText(d.Quote(c)), p)
                : d.LikeIgnoreCase(d.AsText(d.Quote(c)), p));
            conditions.Add("(" + string.Join(" OR ", any) + ")");
        }

        if (!string.IsNullOrWhiteSpace(query.CorrelationValue))
        {
            var idColumns = new[] { ColumnMapping.TraceId, ColumnMapping.CorrelationId, ColumnMapping.SpanId }
                .Select(f => mapping[f]).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var columns = idColumns.Count > 0 ? idColumns : request.TextColumns;
            if (columns.Count > 0)
            {
                var patterns = IdentifierVariants.For(query.CorrelationValue).Select(v => Param("%" + d.EscapeLike(v) + "%")).ToList();
                var any = columns.SelectMany(c => patterns.Select(p => d.LikeIgnoreCase(d.AsText(d.Quote(c)), p)));
                conditions.Add("(" + string.Join(" OR ", any) + ")");
            }
        }

        string orderBy;
        string? skip = null;
        if (request.UsesKeyset)
        {
            var id = d.Quote(mapping[ColumnMapping.RecordId]!);
            orderBy = $"{ts} DESC, {id} DESC";
            if (request.After is { } after)
            {
                var pts = Param(after.Timestamp);
                var pid = Param(after.Id);
                conditions.Add($"({ts} < {pts} OR ({ts} = {pts} AND {id} < {pid}))");
            }
        }
        else
        {
            orderBy = $"{ts} DESC";
            skip = Param(request.Skip);
        }

        var select = new StringBuilder("SELECT * FROM ").Append(request.Source).Append(" AS t");
        if (conditions.Count > 0)
        {
            select.Append(" WHERE ").Append(string.Join(" AND ", conditions));
        }

        var take = Param(request.Take);
        return new BuiltQuery(d.Page(select.ToString(), orderBy, take, skip), parameters);
    }

    /// <summary>A probe that returns the source's columns without rows.</summary>
    public static string Probe(DatabaseDialect dialect, string source) =>
        dialect.Page($"SELECT * FROM {source} AS t WHERE 1 = 0", "(SELECT 1)", "1", null);

    // The cast keeps the types apart: without it, the compiler would turn every DateTime into a DateTimeOffset of the local zone.
    private static object ToParameter(DateTimeOffset value, DatabaseQueryRequest request) => request.TimestampStorage switch
    {
        TimestampStorage.Offset => (object)value,
        TimestampStorage.Utc => value.UtcDateTime,
        _ => DateTime.SpecifyKind(request.AssumeUtc ? value.UtcDateTime : value.ToLocalTime().DateTime, DateTimeKind.Unspecified),
    };

    /// <summary>Text spellings and OpenTelemetry numbers stored for a severity.</summary>
    private static IEnumerable<string> ValuesFor(LogSeverity severity)
    {
        foreach (var token in SeverityMapper.TokensFor(severity))
        {
            yield return token;
        }

        if (SeverityMapper.ToNumber(severity) is { } first)
        {
            var start = first - ((first - 1) % 4);
            for (var n = start; n < start + 4; n++)
            {
                yield return n.ToString(CultureInfo.InvariantCulture);
            }
        }
    }
}
