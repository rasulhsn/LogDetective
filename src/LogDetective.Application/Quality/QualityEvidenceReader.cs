using LogDetective.Application.Queries;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;

namespace LogDetective.Application.Quality;

/// <param name="Entries">In the order of the evidence, masked as the user has set it.</param>
/// <param name="Missing">Examples whose record was not found again.</param>
/// <param name="Problems">Why records are missing.</param>
public sealed record EvidenceRecords(IReadOnlyList<LogEntry> Entries, int Missing, IReadOnlyList<string> Problems);

/// <summary>
/// Finds the original records of a finding again. An analysis keeps only references and masked texts, so the records are
/// taken from memory when they are loaded, and read from their source otherwise.
/// </summary>
public sealed class QualityEvidenceReader(QueryOrchestrator orchestrator)
{
    /// <summary>Times in an index can be rounded, so a little more is read on both sides.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(1);

    public async Task<EvidenceRecords> ReadAsync(
        IReadOnlyCollection<QualityEvidence> evidence, IEnumerable<LogEntry> loaded, IReadOnlyList<LogSource> sources, CancellationToken cancellationToken)
    {
        var wanted = evidence.Select(e => (e.SourceId, e.RecordId)).ToHashSet();
        var found = new Dictionary<(string, string), LogEntry>();
        var problems = new List<string>();
        foreach (var entry in loaded)
        {
            if (wanted.Contains((entry.SourceId, entry.RecordId)))
            {
                found[(entry.SourceId, entry.RecordId)] = entry;
            }
        }

        foreach (var group in evidence.Where(e => !found.ContainsKey((e.SourceId, e.RecordId))).GroupBy(e => e.SourceId))
        {
            if (sources.FirstOrDefault(s => s.Id == group.Key) is not { } source)
            {
                problems.Add($"The source {group.First().Source} is no longer part of the workspace.");
                continue;
            }

            await ReadAsync(source, group.ToList(), found, problems, cancellationToken);
        }

        var entries = evidence.Select(e => found.GetValueOrDefault((e.SourceId, e.RecordId))).OfType<LogEntry>().Distinct().ToList();
        var missing = wanted.Count - found.Count;
        if (missing > 0 && problems.Count == 0)
        {
            problems.Add("Some records are no longer there. The logs were probably rotated, shortened or deleted since the analysis.");
        }

        return new EvidenceRecords(entries, missing, problems);
    }

    private async Task ReadAsync(LogSource source, List<QualityEvidence> evidence, Dictionary<(string, string), LogEntry> found, List<string> problems, CancellationToken cancellationToken)
    {
        // The times of the examples limit what has to be read. Records without a time can be anywhere.
        var isDated = evidence.TrueForAll(e => e.Time is not null);
        var query = new LogQuery
        {
            From = isDated ? evidence.Min(e => e.Time) - Margin : null, To = isDated ? evidence.Max(e => e.Time) + Margin : null, MaxResults = int.MaxValue,
        };
        var open = evidence.Select(e => e.RecordId).ToHashSet(StringComparer.Ordinal);
        await foreach (var item in orchestrator.ExecuteAsync([source], query, cancellationToken))
        {
            switch (item)
            {
                case EntriesReceived received:
                    foreach (var entry in received.Entries)
                    {
                        if (open.Remove(entry.RecordId))
                        {
                            found[(entry.SourceId, entry.RecordId)] = entry;
                        }
                    }

                    if (open.Count == 0)
                    {
                        return;
                    }

                    break;
                case SourceFailed failed:
                    problems.Add($"{source.Name} could not be read: {failed.Message}");
                    break;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }
}
