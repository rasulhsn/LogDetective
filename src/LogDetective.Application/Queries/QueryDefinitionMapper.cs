using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Queries;

/// <summary>Converts the query a user entered (and saved) into an executable <see cref="LogQuery"/>.</summary>
public static class QueryDefinitionMapper
{
    /// <summary>Relative range keys offered in the UI (FR-060), with display names.</summary>
    public static readonly IReadOnlyList<(string Key, string DisplayName)> RelativeRanges =
    [
        ("all", "All time"),
        ("5m", "Last 5 minutes"),
        ("15m", "Last 15 minutes"),
        ("1h", "Last hour"),
        ("24h", "Last 24 hours"),
        ("7d", "Last 7 days"),
        ("custom", "Custom range"),
    ];

    public static TimeSpan? ParseRelativeRange(string? key) => key switch
    {
        "5m" => TimeSpan.FromMinutes(5),
        "15m" => TimeSpan.FromMinutes(15),
        "1h" => TimeSpan.FromHours(1),
        "24h" => TimeSpan.FromHours(24),
        "7d" => TimeSpan.FromDays(7),
        _ => null,
    };

    public static LogQuery ToQuery(QueryDefinition definition, DateTimeOffset now, int maxResults, TimeSpan? timeout)
    {
        DateTimeOffset? from = definition.From;
        DateTimeOffset? to = definition.To;
        if (ParseRelativeRange(definition.RelativeRange) is { } range)
        {
            from = now - range;
            to = null;
        }
        else if (definition.RelativeRange != "custom")
        {
            from = null;
            to = null;
        }

        var severities = new HashSet<LogSeverity>();
        foreach (var name in definition.Severities)
        {
            if (Enum.TryParse<LogSeverity>(name, ignoreCase: true, out var severity))
            {
                severities.Add(severity);
            }
        }

        return new LogQuery
        {
            SearchText = string.IsNullOrEmpty(definition.SearchText) ? null : definition.SearchText,
            SearchMode = definition.UseRegex ? SearchMode.Regex : SearchMode.Text,
            CaseSensitive = definition.CaseSensitive,
            CorrelationValue = string.IsNullOrWhiteSpace(definition.CorrelationValue) ? null : definition.CorrelationValue.Trim(),
            Severities = severities,
            From = from,
            To = to,
            MaxResults = maxResults,
            Timeout = timeout,
        };
    }
}
