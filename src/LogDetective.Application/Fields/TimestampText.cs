using System.Text.RegularExpressions;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Fields;

/// <summary>
/// How the original text of a record writes its time. The parsed timestamp cannot tell whether the source stated a zone
/// or a reader assumed one.
/// </summary>
/// <param name="HasZone">Null when the text is a number since 1970, which needs no zone.</param>
public readonly partial record struct TimestampText(string Text, bool? HasZone)
{
    private const int SearchedLength = 2_000;

    /// <summary>Finds the first timestamp in the original text, or null when the text is missing or has none.</summary>
    public static TimestampText? Find(LogEntry entry)
    {
        if (entry.RawRecord is not { Length: > 0 } raw)
        {
            return null;
        }

        var match = DateRegex().Match(raw, 0, Math.Min(raw.Length, SearchedLength));
        if (match.Success)
        {
            return new TimestampText(match.Value, match.Groups["zone"].Success);
        }

        match = EpochRegex().Match(raw, 0, Math.Min(raw.Length, SearchedLength));
        return match.Success ? new TimestampText(match.Groups["value"].Value, null) : null;
    }

    // Some JSON writers, .NET among them, escape the plus sign of an offset.
    [GeneratedRegex("""(?:\d{4}[-/]?\d{2}[-/]?\d{2}[T ]\d{2}:?\d{2}(?::?\d{2})?(?:[.,]\d{1,9})?|\d{1,2}/[A-Z][a-z]{2}/\d{4}:\d{2}:\d{2}:\d{2})(?<zone>\s?(?:Z|UTC|GMT|(?:[+-]|\\u002[Bb])\d{2}:?\d{2})(?![\d:]))?""", RegexOptions.CultureInvariant)]
    private static partial Regex DateRegex();

    [GeneratedRegex("""(?:"(?:@?timestamp|ts|time|@t|\w*(?:Time|_time)\w*nano)"\s*:\s*"?|^\[?)(?<value>\d{10}(?:\.\d+)?|\d{13}|\d{16}|\d{19})(?!\d)""", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex EpochRegex();
}
