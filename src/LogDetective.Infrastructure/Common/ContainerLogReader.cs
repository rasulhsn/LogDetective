using LogDetective.Domain.Logs;
using LogDetective.Infrastructure.Files.Parsing;

namespace LogDetective.Infrastructure.Common;

/// <summary>Where the lines of a container come from and how its records are named.</summary>
/// <param name="Name">Shown as the origin of the records.</param>
/// <param name="IdPrefix">Makes record IDs unique among all containers.</param>
internal sealed record ContainerOrigin(string SourceId, string Name, string IdPrefix, string ServiceName, string HostName, IReadOnlyDictionary<string, object?> Resource, DateTimeOffset ObservedAt);

/// <summary>
/// Turns the lines a container runtime has stamped with a time into records. Exception continuation lines
/// ("   at ...") are joined to the line before them, separately for each stream.
/// </summary>
internal sealed class ContainerLogReader(ContainerOrigin origin)
{
    private static readonly PlainTextParser LineParser = new(headerMode: false);

    private readonly Dictionary<string, (MultilineAggregator Aggregator, Dictionary<long, DateTimeOffset?> Times)> _streams = [];
    private long _lineNumber;

    /// <summary>Adds a line. Returns the record before it when the line starts a new one.</summary>
    public LogEntry? Push(string text, DateTimeOffset? timestamp, string stream)
    {
        if (!_streams.TryGetValue(stream, out var state))
        {
            state = (new MultilineAggregator(LineParser), []);
            _streams[stream] = state;
        }

        var number = ++_lineNumber;
        state.Times[number] = timestamp;
        return state.Aggregator.Push(text, number) is { } record ? ToEntry(record, stream, state.Times) : null;
    }

    public IEnumerable<LogEntry> Flush()
    {
        foreach (var (stream, state) in _streams)
        {
            if (state.Aggregator.Flush() is { } record)
            {
                yield return ToEntry(record, stream, state.Times);
            }
        }
    }

    /// <summary>A live stream cannot wait for the next line to finish a record: each line is shown as it arrives.</summary>
    public LogEntry Single(string text, DateTimeOffset? timestamp, string stream) => Normalize([text], timestamp, ++_lineNumber, stream);

    private LogEntry ToEntry(RawRecord record, string stream, Dictionary<long, DateTimeOffset?> times)
    {
        times.TryGetValue(record.FirstLineNumber, out var timestamp);
        foreach (var key in times.Keys.Where(k => k <= record.FirstLineNumber + record.Lines.Count - 1).ToList())
        {
            times.Remove(key);
        }

        return Normalize(record.Lines, timestamp, record.FirstLineNumber, stream);
    }

    private LogEntry Normalize(IReadOnlyList<string> lines, DateTimeOffset? timestamp, long number, string stream)
    {
        var context = new ParseContext
        {
            SourceId = origin.SourceId, InputIndex = 0, InputName = origin.Name, Resource = origin.Resource, AssumeUtcForUnzoned = true, ObservedAt = origin.ObservedAt,
        };
        var entry = TextRecordNormalizer.Normalize(lines, timestamp, $"{origin.IdPrefix}:{number}", $"{origin.Name}:{number}", context,
            stream.Length == 0 ? null : new Dictionary<string, object?> { ["docker.stream"] = stream });
        return entry with { ServiceName = entry.ServiceName ?? origin.ServiceName, HostName = entry.HostName ?? origin.HostName };
    }
}
