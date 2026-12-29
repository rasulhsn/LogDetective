using LogDetective.Application.Quality.Records;
using LogDetective.Application.Quality.Statistics;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Quality.Collectors;

/// <summary>How much is written, by whom, and how much of it is written twice.</summary>
public sealed class VolumeCollector : IRecordCollector
{
    /// <summary>A record is compared with this many records before it.</summary>
    public const int DuplicateWindow = 200_000;

    private const int MaxNames = 200;

    private readonly SizeHistogram _sizes = new();
    private readonly Dictionary<ulong, int> _recent = [];
    private readonly Queue<ulong> _order = new();

    internal Dictionary<string, (long Records, long Bytes)> Services { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal Dictionary<string, (long Records, long Bytes)> Sources { get; } = new(StringComparer.Ordinal);

    internal (long Records, long Bytes)[] Levels { get; } = new (long, long)[7];

    internal SizeHistogram Sizes => _sizes;

    public long EstimatedSizes { get; private set; }

    /// <summary>Records that repeat an earlier one exactly, time included. Records without a time can repeat rightly.</summary>
    public long Duplicates { get; private set; }

    /// <summary>Records that could be compared.</summary>
    public long Comparable { get; private set; }

    /// <summary>Set for the current record only.</summary>
    internal bool IsDuplicate { get; private set; }

    public DateTimeOffset? First { get; private set; }

    public DateTimeOffset? Last { get; private set; }

    public void Observe(QualityRecord record)
    {
        _sizes.Add(record.Size);
        EstimatedSizes += record.IsSizeEstimated ? 1 : 0;
        Add(Services, record.Service, record.Size);
        Add(Sources, record.Entry.SourceId, record.Size);
        ref var level = ref Levels[(int)record.Level];
        level = (level.Records + 1, level.Bytes + record.Size);
        IsDuplicate = false;
        if (record.Entry.Timestamp is { } time)
        {
            First = First is null || time < First ? time : First;
            Last = Last is null || time > Last ? time : Last;
            if (record.Entry.RawRecord is { } raw)
            {
                Comparable++;
                IsDuplicate = !Remember(StableHash.Of(raw) ^ StableHash.Of(record.Entry.SourceId));
                Duplicates += IsDuplicate ? 1 : 0;
            }
        }
    }

    private bool Remember(ulong hash)
    {
        _recent.TryGetValue(hash, out var count);
        _recent[hash] = count + 1;
        _order.Enqueue(hash);
        if (_order.Count > DuplicateWindow)
        {
            var oldest = _order.Dequeue();
            if (_recent[oldest] == 1)
            {
                _recent.Remove(oldest);
            }
            else
            {
                _recent[oldest]--;
            }
        }

        return count == 0;
    }

    private static void Add(Dictionary<string, (long, long)> totals, string name, int size)
    {
        if (!totals.ContainsKey(name) && totals.Count >= MaxNames)
        {
            name = RuleTally.Others;
        }

        var (records, bytes) = totals.GetValueOrDefault(name);
        totals[name] = (records + 1, bytes + size);
    }
}
