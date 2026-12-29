using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using LogDetective.Application.Fields;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Quality.Records;

/// <summary>How a record writes its time.</summary>
/// <param name="Text">Null when the record has no text that looks like a time.</param>
/// <param name="HasZone">Null when it is a number since 1970, which needs no zone.</param>
/// <param name="Format">Digits are written as 0, so equal formats are equal texts.</param>
/// <param name="IsAmbiguous">Day and month could be exchanged, or the year has two digits.</param>
public readonly partial record struct RecordTime(string? Text, bool? HasZone, string? Format, bool IsAmbiguous)
{
    private const int MaxFormats = 1_000;
    private static readonly ConcurrentDictionary<string, string> Formats = new(StringComparer.Ordinal);

    internal static RecordTime Read(LogEntry entry, string? field)
    {
        if (field is not null)
        {
            return Of(field, null);
        }

        if (entry.RawRecord is not { Length: > 0 } raw)
        {
            return default;
        }

        // A date with day and month in figures only is not a time that parsers accept, so it has its own search.
        var shortDate = ShortDateRegex().Match(raw, 0, Math.Min(raw.Length, 200));
        if (shortDate.Success)
        {
            return Of(shortDate.Value.Trim(), null);
        }

        return TimestampText.Find(entry) is { } found ? Of(found.Text, found.HasZone) : default;
    }

    private static RecordTime Of(string text, bool? hasZone)
    {
        if (text.Length > 60 || !text.AsSpan().ContainsAnyInRange('0', '9'))
        {
            return default;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            return new RecordTime(text, null, $"number with {text.TakeWhile(char.IsAsciiDigit).Count()} digits", false);
        }

        var zone = ZoneRegex().Match(text);
        var date = ShortDateRegex().Match(text);
        var isAmbiguous = date.Success && int.Parse(date.Groups["a"].Value, CultureInfo.InvariantCulture) <= 12 && int.Parse(date.Groups["b"].Value, CultureInfo.InvariantCulture) <= 12;
        return new RecordTime(text, hasZone ?? zone.Success, FormatOf(text), isAmbiguous);
    }

    private static string FormatOf(string text)
    {
        Span<char> buffer = stackalloc char[60];
        var length = 0;
        var isFraction = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsAsciiDigit(c))
            {
                if (!isFraction)
                {
                    buffer[length++] = '0';
                }

                continue;
            }

            // The number of decimal places varies with the value in some libraries and is a matter of precision, not of the format.
            isFraction = c is '.' or ',' && length >= 2 && buffer[length - 1] == '0' && text.AsSpan(0, i).Contains(':');
            buffer[length++] = c is '+' or '-' && text.AsSpan(0, i).Contains(':') ? '±' : char.IsAsciiLetterLower(c) && i > 0 && char.IsAsciiLetter(text[i - 1]) ? 'a' : char.IsAsciiLetter(c) && c is not ('T' or 'Z') ? 'A' : c;
            if (isFraction)
            {
                buffer[length++] = 'f';
            }
        }

        var lookup = Formats.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.TryGetValue(buffer[..length], out var known))
        {
            return known;
        }

        var format = buffer[..length].ToString();
        return Formats.Count < MaxFormats ? Formats.GetOrAdd(format, format) : format;
    }

    [GeneratedRegex(@"(?:Z|UTC|GMT|(?<=\d\s?)[+-]\d{2}:?\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex ZoneRegex();

    [GeneratedRegex(@"^[\s\[""]*(?<a>\d{1,2})[/.\-](?<b>\d{1,2})[/.\-](?:\d{4}|\d{2})[ T,]+\d{1,2}:\d{2}(?::\d{2})?(?:[.,]\d+)?(?:\s?(?:AM|PM))?(?:\s?(?:Z|UTC|[+-]\d{2}:?\d{2}))?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ShortDateRegex();
}
