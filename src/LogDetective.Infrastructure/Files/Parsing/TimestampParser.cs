using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LogDetective.Infrastructure.Files.Parsing;

/// <summary>
/// Parses timestamps found in log records. Timestamps with an offset keep it; timestamps without zone
/// information are interpreted according to the configured assumption. Nothing is ever invented.
/// </summary>
public static partial class TimestampParser
{
    private static readonly string[] ExactFormats =
    [
        "yyyy-MM-dd HH:mm:ss.FFFFFFF zzz",
        "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz",
        "yyyy-MM-dd HH:mm:ss zzz",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy/MM/dd HH:mm:ss.FFFFFFF",
        "yyyy/MM/dd HH:mm:ss",
        "yyyyMMdd HH:mm:ss.FFFFFFF",
        "yyyyMMddTHHmmss.FFFFFFFZ",
        "dd/MMM/yyyy:HH:mm:ss zzz",
    ];

    /// <summary>Matches a timestamp at the very start of a line (optionally after '[').</summary>
    [GeneratedRegex(@"^\[?(?<ts>\d{4}[-/]\d{2}[-/]\d{2}[T ]\d{2}:\d{2}:\d{2}(?:[.,]\d{1,9})?(?:\s?(?:Z|[+-]\d{2}:?\d{2}))?)\]?", RegexOptions.CultureInvariant)]
    public static partial Regex LeadingTimestampRegex();

    public static bool TryParse(string? text, bool assumeUtc, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var candidate = text.Trim();

        // "2026-12-04 10:00:00,123" (log4j, Python) uses a comma for fractional seconds.
        if (CommaFractionRegex().IsMatch(candidate))
        {
            candidate = CommaFractionRegex().Replace(candidate, "$1.$2", 1);
        }

        // "+0100" offsets are not understood by the round-trip parser.
        candidate = CompactOffsetRegex().Replace(candidate, "$1:$2");

        var styles = DateTimeStyles.AllowWhiteSpaces |
                     (assumeUtc ? DateTimeStyles.AssumeUniversal : DateTimeStyles.AssumeLocal);

        if (DateTimeOffset.TryParseExact(candidate, ExactFormats, CultureInfo.InvariantCulture, styles, out value))
        {
            return true;
        }

        if (LooksLikeDate(candidate) &&
            DateTimeOffset.TryParse(candidate, CultureInfo.InvariantCulture, styles, out value))
        {
            return true;
        }

        if (double.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return TryFromEpoch(number, out value);
        }

        return false;
    }

    public static bool TryParse(JsonElement element, bool assumeUtc, out DateTimeOffset value)
    {
        value = default;
        return element.ValueKind switch
        {
            JsonValueKind.String => TryParse(element.GetString(), assumeUtc, out value),
            JsonValueKind.Number => element.TryGetDouble(out var number) && TryFromEpoch(number, out value),
            _ => false,
        };
    }

    /// <summary>Unix epoch in seconds, milliseconds, microseconds or nanoseconds, chosen by magnitude.</summary>
    public static bool TryFromEpoch(double number, out DateTimeOffset value)
    {
        value = default;
        if (number <= 0 || double.IsNaN(number) || double.IsInfinity(number))
        {
            return false;
        }

        double milliseconds = number switch
        {
            < 1e11 => number * 1000,
            < 1e14 => number,
            < 1e17 => number / 1000,
            _ => number / 1_000_000,
        };

        try
        {
            value = DateTimeOffset.FromUnixTimeMilliseconds((long)milliseconds)
                .AddTicks((long)((milliseconds - Math.Floor(milliseconds)) * TimeSpan.TicksPerMillisecond));
            return value.Year is >= 1990 and <= 2200;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool LooksLikeDate(string text) =>
        text.Length >= 8 && char.IsAsciiDigit(text[0]) && (text.Contains('-') || text.Contains('/') || text.Contains('T'));

    [GeneratedRegex(@"(:\d{2}),(\d{1,9})")]
    private static partial Regex CommaFractionRegex();

    [GeneratedRegex(@"(\s?[+-]\d{2})(\d{2})$")]
    private static partial Regex CompactOffsetRegex();
}
