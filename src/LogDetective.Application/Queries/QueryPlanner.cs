using LogDetective.Application.Search;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;

namespace LogDetective.Application.Queries;

/// <summary>
/// The result of planning one query for one source: what the connector receives, what is applied locally,
/// and the user-visible plan. Unsupported conditions are moved to the local residual, never dropped.
/// </summary>
public sealed record PlannedQuery(QueryPlan Plan, LogQuery RemoteQuery, LogQuery LocalResidual)
{
    public bool CanExecute => Plan.Support != QuerySupport.Unsupported;
}

/// <summary>Splits a unified query into the part a source executes and the part executed locally (section 12.4).</summary>
public sealed class QueryPlanner(TimeProvider time)
{
    public QueryPlanner()
        : this(TimeProvider.System)
    {
    }

    public PlannedQuery Plan(string sourceId, LogSourceCapabilities capabilities, LogQuery query)
    {
        var validation = LocalQueryFilter.Validate(query);
        if (validation.Count > 0)
        {
            return Unsupported(sourceId, query, validation);
        }

        // Local sources: everything executes on this machine; the connector only streams records.
        if (capabilities.IsLocal)
        {
            if (!string.IsNullOrWhiteSpace(query.NativeQuery))
            {
                return Unsupported(sourceId, query, ["This source has no native query language."]);
            }

            var localConditions = LocalQueryFilter.Compile(query).Conditions;
            var plan = new QueryPlan
            {
                SourceId = sourceId,
                Mode = QueryExecutionMode.Local,
                Support = QuerySupport.FullySupported,
                LocalConditions = localConditions,
            };

            var streamQuery = Strip(query) with { PageSize = query.PageSize, MaxResults = query.MaxResults };
            return new PlannedQuery(plan, streamQuery, query);
        }

        var remote = new List<string>();
        var local = new List<string>();
        var notes = new List<string>();
        var remoteQuery = Strip(query) with
        {
            PageSize = query.PageSize,
            MaxResults = query.MaxResults,
            Cursor = query.Cursor,
            Timeout = query.Timeout,
            NativeQuery = query.NativeQuery,
            Sorting = query.Sorting,
        };
        var residual = Strip(query) with { CaseSensitive = query.CaseSensitive, SearchMode = query.SearchMode };

        if (!string.IsNullOrWhiteSpace(query.NativeQuery))
        {
            remote.Add($"Native query: {query.NativeQuery}");
        }

        if (query.From is null && capabilities.DefaultLookback is { } lookback && string.IsNullOrWhiteSpace(query.NativeQuery))
        {
            // Never turn "all time" into an unrestricted scan of a remote system: search a bounded window and say so.
            var to = query.To ?? time.GetUtcNow();
            query = query with { From = to - lookback, To = query.To };
            notes.Add($"No start time was selected, so this source is searched for the {FormatSpan(lookback)} before " +
                      $"{(query.To is null ? "now" : "the selected end")}. Choose a time range to search further back.");
        }

        if (query.HasTimeRange)
        {
            if (capabilities.SupportsTimeFiltering)
            {
                remoteQuery = remoteQuery with { From = query.From, To = query.To };
                remote.Add("Time range");
            }
            else
            {
                residual = residual with { From = query.From, To = query.To };
                local.Add("Time range");
            }
        }

        if (query.Severities.Count > 0)
        {
            if (capabilities.SupportsSeverityFiltering)
            {
                remoteQuery = remoteQuery with { Severities = query.Severities };
                remote.Add("Severity");
            }
            else
            {
                residual = residual with { Severities = query.Severities };
                local.Add("Severity");
            }
        }

        if (!string.IsNullOrEmpty(query.SearchText))
        {
            var supported = query.SearchMode == SearchMode.Regex
                ? capabilities.SupportsRegex
                : capabilities.SupportsFullTextSearch;
            if (supported)
            {
                remoteQuery = remoteQuery with
                {
                    SearchText = query.SearchText,
                    SearchMode = query.SearchMode,
                    CaseSensitive = query.CaseSensitive,
                };
                remote.Add(query.SearchMode == SearchMode.Regex ? "Regex search" : "Text search");
            }
            else
            {
                residual = residual with { SearchText = query.SearchText };
                local.Add(query.SearchMode == SearchMode.Regex ? "Regex search" : "Text search");
            }
        }

        if (!string.IsNullOrWhiteSpace(query.CorrelationValue))
        {
            var idFields = new[] { WellKnownFields.TraceId, WellKnownFields.CorrelationId, WellKnownFields.SpanId };
            if (capabilities.SupportsServerSideFiltering && idFields.All(capabilities.ServerSideFilterFields.Contains))
            {
                remoteQuery = remoteQuery with { CorrelationValue = query.CorrelationValue };
                remote.Add("Identifier match");
            }
            else
            {
                residual = residual with { CorrelationValue = query.CorrelationValue };
                local.Add("Identifier match");
            }
        }

        var remoteFilters = new List<LogFilter>();
        var localFilters = new List<LogFilter>();
        foreach (var filter in query.Filters)
        {
            var pushDown = capabilities.SupportsServerSideFiltering &&
                           capabilities.ServerSideFilterFields.Contains(filter.Field);
            (pushDown ? remoteFilters : localFilters).Add(filter);
            (pushDown ? remote : local).Add(filter.ToString());
        }

        remoteQuery = remoteQuery with { Filters = remoteFilters };
        residual = residual with { Filters = localFilters };

        if (query.OnlyMalformed)
        {
            residual = residual with { OnlyMalformed = true };
            local.Add("Malformed records only");
        }

        if (local.Count > 0)
        {
            notes.Add("Some conditions run on this machine after retrieval. More records are transferred, and the " +
                      "result can be incomplete if the retrieval limit is reached before enough matches are found.");
        }

        var mode = local.Count == 0 ? QueryExecutionMode.Remote : QueryExecutionMode.Hybrid;
        var support = local.Count == 0 ? QuerySupport.FullySupported : QuerySupport.PartiallySupported;

        return new PlannedQuery(
            new QueryPlan
            {
                SourceId = sourceId,
                Mode = mode,
                Support = support,
                RemoteConditions = remote,
                LocalConditions = local,
                Notes = notes,
            },
            remoteQuery,
            residual);
    }

    private static PlannedQuery Unsupported(string sourceId, LogQuery query, IReadOnlyList<string> reasons) =>
        new(
            new QueryPlan
            {
                SourceId = sourceId,
                Mode = QueryExecutionMode.Local,
                Support = QuerySupport.Unsupported,
                UnsupportedReasons = reasons,
            },
            query,
            query);

    private static string FormatSpan(TimeSpan span) => span switch
    {
        { TotalDays: >= 1 } when span.TotalDays % 1 == 0 => span.TotalDays == 1 ? "24 hours" : $"{span.TotalDays:0} days",
        { TotalHours: >= 1 } => $"{span.TotalHours:0.#} hours",
        _ => $"{span.TotalMinutes:0} minutes",
    };

    /// <summary>A query with no conditions.</summary>
    private static LogQuery Strip(LogQuery query) => new()
    {
        PageSize = query.PageSize,
        MaxResults = query.MaxResults,
    };
}
