using System.Text;
using LogDetective.Domain.Logs;
using LogDetective.Infrastructure.Files.Parsing;

namespace LogDetective.Infrastructure.Files.Tail;

/// <summary>
/// Turns the bytes that are appended to a file into records. Characters and lines may arrive in pieces: what is incomplete
/// waits here for its rest. Memory stays bounded even if a line never ends.
/// </summary>
internal sealed class TailLines(Encoding encoding, IRecordParser parser, ParseContext context, FileConnectorOptions options, long lastLineNumber)
{
    private readonly Decoder _decoder = encoding.GetDecoder();
    private readonly MultilineAggregator _aggregator = new(parser, options.MaxRecordLines, options.MaxRecordChars);
    private readonly StringBuilder _partialLine = new();
    private char[] _chars = [];

    public long LineNumber { get; private set; } = lastLineNumber;

    /// <summary>True while the beginning of a line has arrived but not its end.</summary>
    public bool HasPartialLine => _partialLine.Length > 0;

    /// <summary>Adds bytes and returns the records that are now complete.</summary>
    public IReadOnlyList<LogEntry> Add(ReadOnlySpan<byte> bytes)
    {
        var needed = encoding.GetMaxCharCount(bytes.Length);
        if (_chars.Length < needed)
        {
            _chars = new char[needed];
        }

        var entries = new List<LogEntry>();
        var rest = _chars.AsSpan(0, _decoder.GetChars(bytes, _chars, flush: false));
        while (rest.IndexOf('\n') is var end and >= 0)
        {
            Append(rest[..end]);
            Complete(entries);
            rest = rest[(end + 1)..];
        }

        Append(rest);
        return entries;
    }

    /// <summary>Returns what is still waiting. Called when the writer has been quiet for a while or the file has ended.</summary>
    public IReadOnlyList<LogEntry> Flush()
    {
        var entries = new List<LogEntry>();
        if (HasPartialLine)
        {
            Complete(entries);
        }

        if (_aggregator.Flush() is { } record && parser.Parse(record, context) is { } entry)
        {
            entries.Add(entry);
        }

        return entries;
    }

    /// <summary>Forgets the beginning of a character or line whose rest will not come.</summary>
    public void Reset()
    {
        _decoder.Reset();
        _partialLine.Clear();
    }

    private void Append(ReadOnlySpan<char> text)
    {
        var room = options.MaxRecordChars + 1 - _partialLine.Length;
        _partialLine.Append(text[..Math.Min(text.Length, Math.Max(0, room))]);
    }

    private void Complete(List<LogEntry> entries)
    {
        var line = _partialLine.ToString().TrimEnd('\r');
        _partialLine.Clear();
        LineNumber++;
        if (_aggregator.Push(line, LineNumber) is { } record && parser.Parse(record, context) is { } entry)
        {
            entries.Add(entry);
        }
    }
}
