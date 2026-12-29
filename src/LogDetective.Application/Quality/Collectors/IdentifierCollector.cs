using LogDetective.Application.Quality.Records;
using LogDetective.Application.Quality.Statistics;

namespace LogDetective.Application.Quality.Collectors;

/// <summary>How each identifier of an operation is used: how often, for how long and by which services.</summary>
public sealed class IdentifierCollector : IRecordCollector
{
    public const int MaxIdentifiers = 400_000;

    private readonly Dictionary<ulong, Use> _uses = [];
    private readonly Dictionary<string, int> _services = new(StringComparer.OrdinalIgnoreCase);

    internal struct Use
    {
        public long First;
        public long Last;
        public int Count;

        /// <summary>One bit per service. The 63rd and later services share the last bit.</summary>
        public ulong Services;
    }

    /// <summary>There were more identifiers than are kept.</summary>
    public bool IsLimited { get; private set; }

    internal IReadOnlyDictionary<ulong, Use> Uses => _uses;

    internal IReadOnlyDictionary<string, int> Services => _services;

    /// <summary>The use of the identifier of the current record, itself included. Null when it has none.</summary>
    internal Use? Current { get; private set; }

    public void Observe(QualityRecord record)
    {
        Current = null;
        if (record.IsUnreadable || record.OperationId is not { } id)
        {
            return;
        }

        if (!_services.TryGetValue(record.Service, out var service))
        {
            _services[record.Service] = service = Math.Min(_services.Count, 63);
        }

        var hash = StableHash.Of(id);
        var isKnown = _uses.TryGetValue(hash, out var use);
        if (!isKnown && _uses.Count >= MaxIdentifiers)
        {
            IsLimited = true;
            return;
        }

        var time = record.Entry.Timestamp?.UtcTicks ?? 0;
        use.First = use.First == 0 || (time != 0 && time < use.First) ? time : use.First;
        use.Last = Math.Max(use.Last, time);
        use.Count++;
        use.Services |= 1UL << service;
        _uses[hash] = use;
        Current = use;
    }
}
