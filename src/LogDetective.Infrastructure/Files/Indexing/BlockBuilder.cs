using System.Runtime.InteropServices;
using LogDetective.Application.Common;
using LogDetective.Domain.Logs;

namespace LogDetective.Infrastructure.Files.Indexing;

/// <summary>What the index knows about one block of a file. Written as it is, followed by the filter.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct BlockMeta
{
    public const byte BlockKind = 1;
    public const byte HeaderKind = 2;

    public byte Kind;
    public byte Severities;
    public byte Malformed;

    /// <summary>Records of a block, or bytes of a header text.</summary>
    public int Count;
    public long Start;
    public long End;
    public long FirstLine;
    public long NextLine;

    /// <summary>Range of the timestamps in UTC. Empty (minimum above maximum) when no record has one.</summary>
    public long MinTicks;
    public long MaxTicks;

    /// <summary>Hash of the bytes before <see cref="End"/>, to notice that the file was replaced.</summary>
    public long TailHash;

    /// <summary>Number of the header entry that applies after the block, counted from one. Zero when there is none.</summary>
    public long HeaderEntry;
}

/// <summary>Collects what the index stores about the records of one block.</summary>
internal sealed class BlockBuilder(long start, long firstLine)
{
    private readonly byte[] _filter = new byte[BlockFilter.Bytes];
    private BlockMeta _meta = NewMeta(start, firstLine);

    public long Start => _meta.Start;

    public ReadOnlySpan<byte> Filter => _filter;

    public void Add(LogEntry entry)
    {
        _meta.Count++;
        _meta.Severities |= BlockConditions.Mask(entry.Severity);
        _meta.Malformed |= entry.IsMalformed ? (byte)1 : (byte)0;
        if (entry.Timestamp is { } time)
        {
            _meta.MinTicks = Math.Min(_meta.MinTicks, time.UtcTicks);
            _meta.MaxTicks = Math.Max(_meta.MaxTicks, time.UtcTicks);
        }

        // Exactly the texts that LocalQueryFilter searches.
        BlockFilter.AddText(_filter, entry.Body);
        BlockFilter.AddText(_filter, entry.ExceptionType);
        BlockFilter.AddText(_filter, entry.ExceptionMessage);
        BlockFilter.AddText(_filter, entry.StackTrace);
        BlockFilter.AddText(_filter, entry.CorrelationId);
        BlockFilter.AddText(_filter, entry.TraceId);
        BlockFilter.AddText(_filter, entry.ServiceName);
        BlockFilter.AddText(_filter, entry.HostName);
        foreach (var value in entry.Attributes.Values)
        {
            BlockFilter.AddText(_filter, value as string);
        }

        if (!ReferenceEquals(entry.RawRecord, entry.Body))
        {
            BlockFilter.AddText(_filter, entry.RawRecord);
        }

        // And the identifiers that CorrelationEngine compares.
        BlockFilter.AddIdentifier(_filter, entry.TraceId);
        BlockFilter.AddIdentifier(_filter, entry.CorrelationId);
        BlockFilter.AddIdentifier(_filter, entry.SpanId);
        if (entry.Attributes.Count > 0)
        {
            foreach (var field in FieldAliases.IdentifierFields)
            {
                if (entry.Attributes.TryGetValue(field, out var value))
                {
                    BlockFilter.AddIdentifier(_filter, value?.ToString());
                }
            }
        }
    }

    public BlockMeta Complete(long end, long nextLine) => _meta with { End = end, NextLine = nextLine };

    /// <summary>Starts the next block.</summary>
    public void Restart(long start, long firstLine)
    {
        _filter.AsSpan().Clear();
        _meta = NewMeta(start, firstLine);
    }

    private static BlockMeta NewMeta(long start, long firstLine) =>
        new() { Kind = BlockMeta.BlockKind, Start = start, FirstLine = firstLine, MinTicks = long.MaxValue, MaxTicks = long.MinValue };
}
