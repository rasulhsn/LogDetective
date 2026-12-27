namespace LogDetective.Application.Ldql.Editing;

public sealed record QueryTemplate(string Name, string Description, string Text);

/// <summary>Starting points for common investigations. They are ordinary queries and can be edited freely.</summary>
public static class QueryTemplates
{
    public static readonly IReadOnlyList<QueryTemplate> All =
    [
        new("Recent errors", "Errors of the last day, newest first",
            """
            FROM all_sources
            LAST 24h
            WHERE level >= "Error"
            ORDER BY timestamp DESC
            LIMIT 500
            """),
        new("Most frequent errors", "Error patterns by service, with first and last occurrence",
            """
            FROM all_sources
            WHERE level >= "Error"
            GROUP BY service, error_pattern
              AGGREGATE min(timestamp) AS first_seen, max(timestamp) AS last_seen
            ORDER BY count DESC
            LIMIT 100
            """),
        new("Errors over time", "Number of errors in each five-minute interval",
            """
            FROM all_sources
            WHERE level >= "Error"
            GROUP BY bucket(timestamp, 5m) AS time, service
            ORDER BY time
            """),
        new("Requests across services", "Correlated records that touched more than one service",
            """
            FROM all_sources
            CORRELATE BY correlation_id
            WHERE service_count > 1
            ORDER BY duration DESC
            LIMIT 100
            """),
        new("Slow operations", "Duration percentiles of records that report a duration",
            """
            FROM all_sources
            WHERE duration IS NOT NULL
            GROUP BY service, template
              AGGREGATE percentile(duration, 95) AS p95, max(duration) AS slowest
            ORDER BY p95 DESC
            LIMIT 100
            """),
        new("Incomplete processes", "Processes that started but have no observed end",
            """
            FROM all_sources
            SEQUENCE BY correlation_id WITHIN 5m
              "started" AS started
              THEN "completed" AS completed
              FIND INCOMPLETE
            """),
        new("Value taken from messages", "Groups records by a value that is only in the message text",
            """
            FROM all_sources
            EXTRACT order_id FROM message USING REGEX "OrderId[=: ]+(\w+)"
            WHERE order_id IS NOT NULL
            GROUP BY order_id
              AGGREGATE min(timestamp) AS first_seen, max(level) AS worst_level
            ORDER BY count DESC
            """),
    ];
}
