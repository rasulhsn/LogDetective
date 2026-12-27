using LogDetective.Domain.Analysis;
using LogDetective.Domain.Logs;

namespace LogDetective.Desktop.Services;

/// <summary>
/// The records currently shown in the explorer, shared with the analysis pages. Bounded by the query's maximum
/// result count; <see cref="Accuracy"/> says whether it holds every matching record (FR-084).
/// </summary>
public sealed class ResultsStore
{
    public BatchObservableCollection<LogEntry> Entries { get; } = [];

    public ResultAccuracy Accuracy { get; set; } = ResultAccuracy.ExactLocal;

    public string? AccuracyReason { get; set; }

    /// <summary>Incremented whenever a new result set starts, so dependants can detect staleness.</summary>
    public int Version { get; private set; }

    public bool IsLiveTail { get; set; }

    public void Reset()
    {
        Entries.Clear();
        Accuracy = ResultAccuracy.ExactLocal;
        AccuracyReason = null;
        IsLiveTail = false;
        Version++;
    }

    /// <summary>Replaces the results with records that are already in memory.</summary>
    public void Load(IReadOnlyCollection<LogEntry> entries, ResultAccuracy accuracy, string? reason)
    {
        Reset();
        Accuracy = accuracy;
        AccuracyReason = reason;
        Entries.AddRange(entries);
    }
}
