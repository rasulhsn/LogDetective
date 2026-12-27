namespace LogDetective.Infrastructure.Files.Parsing;

/// <summary>
/// Groups physical lines into logical records (FR-012) using the parser's record-start rule.
/// Records are bounded in lines and characters so one pathological record cannot exhaust memory.
/// </summary>
public sealed class MultilineAggregator(IRecordParser parser, int maxLines = 2_000, int maxChars = 2 * 1024 * 1024)
{
    private RawRecord? _current;

    /// <summary>Feeds one line. Returns the completed previous record when this line starts a new one.</summary>
    public RawRecord? Push(string line, long lineNumber)
    {
        if (line.Length == 0 && _current is null)
        {
            return null;
        }

        if (_current is null)
        {
            parser.IsRecordStart(line);
            _current = new RawRecord(lineNumber);
            _current.Add(line, maxLines, maxChars);
            return null;
        }

        if (parser.IsRecordStart(line) && line.Length > 0)
        {
            var completed = _current;
            _current = new RawRecord(lineNumber);
            _current.Add(line, maxLines, maxChars);
            return completed;
        }

        _current.Add(line, maxLines, maxChars);
        return null;
    }

    public bool HasPending => _current is not null;

    /// <summary>Returns the pending record (end of input, or idle during tail).</summary>
    public RawRecord? Flush()
    {
        var completed = _current;
        _current = null;
        return completed;
    }

    public static async IAsyncEnumerable<RawRecord> AggregateAsync(
        IAsyncEnumerable<(string Line, long Number)> lines,
        IRecordParser parser,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var aggregator = new MultilineAggregator(parser);
        await foreach (var (line, number) in lines.WithCancellation(cancellationToken))
        {
            if (aggregator.Push(line, number) is { } record)
            {
                yield return record;
            }
        }

        if (aggregator.Flush() is { } last)
        {
            yield return last;
        }
    }
}
