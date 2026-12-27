using LogDetective.Application.Queries;
using LogDetective.Domain.Correlation;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;

namespace LogDetective.Application.Correlation;

/// <summary>Cross-source identifier search (FR-066..072): queries every selected source and builds a timeline.</summary>
public sealed class CorrelationService(QueryOrchestrator orchestrator, CorrelationEngine engine)
{
    public async Task<CorrelationResult> SearchAsync(
        IReadOnlyList<LogSource> sources,
        string identifier,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int maxResults,
        IProgress<long>? progress,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        var query = new LogQuery
        {
            CorrelationValue = identifier.Trim(),
            From = from,
            To = to,
            MaxResults = maxResults,
        };

        var matches = new List<CorrelationMatch>();
        var outcomes = new List<QueryEvent>();
        QueryCompleted? completed = null;

        await foreach (var evt in orchestrator.ExecuteAsync(sources, query, ct))
        {
            switch (evt)
            {
                case EntriesReceived received:
                    foreach (var entry in received.Entries)
                    {
                        // Classify with the engine so every match carries its method (FR-071).
                        if (engine.Match(entry, identifier) is { } match)
                        {
                            matches.Add(match);
                        }
                    }

                    progress?.Report(matches.Count);
                    break;
                case QueryCompleted done:
                    completed = done;
                    break;
                default:
                    outcomes.Add(evt);
                    break;
            }
        }

        return new CorrelationResult(identifier, CorrelationEngine.BuildTimeline(matches), outcomes, completed);
    }
}

public sealed record CorrelationResult(
    string Identifier,
    CorrelationTimeline Timeline,
    IReadOnlyList<QueryEvent> SourceOutcomes,
    QueryCompleted? Completion)
{
    public int MatchCount => Timeline.Dated.Count + Timeline.Undated.Count;
}
