using LogDetective.Application.Quality.Records;
using LogDetective.Application.Quality.Statistics;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Quality.Collectors;

/// <summary>
/// Keeps the records of whole operations. When there are too many, half of all operations are given up, chosen by a hash of
/// their identifier: what remains is complete, and the same operations remain in every run.
/// </summary>
internal sealed class OperationSampler(int limit) : IRecordCollector
{
    private const int MaxBody = 2_000;

    private List<(ulong Hash, LogEntry Entry)> _kept = [];

    /// <summary>1: every operation. 8: about one in eight.</summary>
    public ulong Divisor { get; private set; } = 1;

    public long Records { get; private set; }

    public IReadOnlyList<LogEntry> Entries => _kept.Select(k => k.Entry).ToList();

    public void Observe(QualityRecord record)
    {
        // The identifier that most services pass on comes first, so the parts of an operation stay together.
        var id = record[FieldRole.CorrelationId] ?? record.OperationId;
        if (id is null || record.IsUnreadable)
        {
            return;
        }

        Records++;
        var hash = StableHash.Of(id);
        if (hash % Divisor != 0)
        {
            return;
        }

        _kept.Add((hash, Reduced(record.Entry)));
        while (_kept.Count > limit)
        {
            Divisor *= 2;
            _kept = _kept.Where(k => k.Hash % Divisor == 0).ToList();
        }
    }

    /// <summary>The original text and the stack trace are the largest parts and are not needed to connect records.</summary>
    private static LogEntry Reduced(LogEntry entry) => entry with
    {
        RawRecord = null, StackTrace = entry.StackTrace is null ? null : string.Empty, Body = entry.Body.Length > MaxBody ? entry.Body[..MaxBody] : entry.Body,
    };
}
