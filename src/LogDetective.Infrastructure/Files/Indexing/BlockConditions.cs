using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;

namespace LogDetective.Infrastructure.Files.Indexing;

/// <summary>
/// The part of a query that can rule out a whole block. A condition the index knows nothing about is ignored here: every
/// record that is read is checked against the complete query later.
/// </summary>
internal sealed class BlockConditions
{
    private readonly long _from = long.MinValue;
    private readonly long _to = long.MaxValue;
    private readonly bool _needsTime;
    private readonly byte _severities = byte.MaxValue;
    private readonly bool _onlyMalformed;
    private readonly int[] _slots;

    public BlockConditions(LogQuery? query)
    {
        var slots = new HashSet<int>();
        if (query is not null)
        {
            _from = query.From?.UtcTicks ?? _from;
            _to = query.To?.UtcTicks ?? _to;
            _needsTime = query.HasTimeRange;
            _onlyMalformed = query.OnlyMalformed;
            if (query.Severities.Count > 0)
            {
                _severities = query.Severities.Aggregate((byte)0, (mask, s) => (byte)(mask | Mask(s)));
            }

            if (query.SearchMode == SearchMode.Text && !string.IsNullOrEmpty(query.SearchText))
            {
                slots.UnionWith(BlockFilter.SlotsOfText(query.SearchText));
            }

            slots.UnionWith(BlockFilter.SlotsOfIdentifier(query.CorrelationValue));
            foreach (var filter in query.Filters.Where(f => f.Value is not null && IsIndexed(f.Field)))
            {
                if (filter.Operator is FilterOperator.Equals or FilterOperator.Contains or FilterOperator.StartsWith)
                {
                    slots.UnionWith(BlockFilter.SlotsOfText(filter.Value!));
                }
            }
        }

        _slots = [.. slots];
    }

    public static byte Mask(LogSeverity severity) => (byte)(1 << (int)severity);

    public bool MayMatch(in BlockMeta block, ReadOnlySpan<byte> filter) =>
        (!_needsTime || (block.MaxTicks >= _from && block.MinTicks <= _to)) &&
        (block.Severities & _severities) != 0 &&
        (!_onlyMalformed || block.Malformed != 0) &&
        BlockFilter.HasAll(filter, _slots);

    /// <summary>Fields whose text <see cref="BlockBuilder"/> puts into the filter. Attributes can be numbers, so they are not among them.</summary>
    private static bool IsIndexed(string field) => field is
        WellKnownFields.Body or WellKnownFields.TraceId or WellKnownFields.CorrelationId or WellKnownFields.ServiceName or
        WellKnownFields.HostName or WellKnownFields.ExceptionType or WellKnownFields.ExceptionMessage;
}
