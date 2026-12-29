using LogDetective.Domain.Logs;

namespace LogDetective.Application.Parsing;

/// <summary>One logical record: a first line plus its continuation lines (stack traces etc.).</summary>
public sealed class RawRecord(long firstLineNumber)
{
    private readonly List<string> _lines = new(1);
    private int _length;

    public long FirstLineNumber { get; } = firstLineNumber;

    public IReadOnlyList<string> Lines => _lines;

    public int Length => _length;

    /// <summary>True when lines were dropped because the record exceeded the configured bounds.</summary>
    public bool IsTruncated { get; private set; }

    public void Add(string line, int maxLines, int maxChars)
    {
        if (_lines.Count >= maxLines)
        {
            IsTruncated = true;
            return;
        }

        if (_length + line.Length > maxChars)
        {
            // Keep what fits, so an oversized record still shows how it begins.
            IsTruncated = true;
            line = line[..Math.Max(0, Math.Min(line.Length, maxChars - _length))];
            if (line.Length == 0)
            {
                return;
            }
        }

        _lines.Add(line);
        _length += line.Length + 1;
    }

    public string Text => _lines.Count == 1 ? _lines[0] : string.Join('\n', _lines);
}

/// <summary>Per-input facts shared by every record of one file.</summary>
public sealed class ParseContext
{
    public required string SourceId { get; init; }

    /// <summary>Ordinal of the input inside the source; makes record ids unique across files.</summary>
    public required int InputIndex { get; init; }

    public required string InputName { get; init; }

    /// <summary>Shared, immutable resource attributes (file path...). One instance per input, not per record.</summary>
    public required IReadOnlyDictionary<string, object?> Resource { get; init; }

    /// <summary>True: timestamps without zone are UTC. False: they are local machine time.</summary>
    public bool AssumeUtcForUnzoned { get; init; }

    public DateTimeOffset ObservedAt { get; init; } = DateTimeOffset.UtcNow;

    public string RecordId(long lineNumber) => $"{InputIndex}:{lineNumber}";

    /// <summary>
    /// Stands between the name of the input and the position in <see cref="OriginalRecordId"/>. A line number is written as
    /// <c>app.log:12</c>; readers that only know another position say so, because it must not be taken for a line number.
    /// </summary>
    public string PositionMark { get; init; } = ":";

    public string OriginalRecordId(long lineNumber) => $"{InputName}{PositionMark}{lineNumber}";
}

/// <summary>
/// Parses records of one format. Instances are created per input and may keep per-input state
/// (for example the CSV header), so they are never shared between files.
/// </summary>
public interface IRecordParser
{
    string Id { get; }

    /// <summary>True when the line begins a new record; false when it continues the current one.</summary>
    bool IsRecordStart(string line);

    /// <summary>Parses a record. Returns null for records that carry no log data (for example a CSV header).</summary>
    LogEntry? Parse(RawRecord record, ParseContext context);

    /// <summary>Called when reading starts in the middle of a file, with the first lines of it. Formats with a header take it from there.</summary>
    void ReadHeader(IReadOnlyList<string> firstLines)
    {
    }

    /// <summary>
    /// Lines that put a new instance into the current state through <see cref="ReadHeader"/>, so reading can continue at any
    /// later record. Null (the default) means that this is not possible; files of the format are then not indexed.
    /// </summary>
    IReadOnlyList<string>? Header => null;

    /// <summary>Changes when the parser would read the same text differently, for example with other settings.</summary>
    string Revision => string.Empty;
}
