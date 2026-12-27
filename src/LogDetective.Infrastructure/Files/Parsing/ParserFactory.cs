using System.Text.RegularExpressions;

namespace LogDetective.Infrastructure.Files.Parsing;

/// <summary>Creates a fresh parser instance per input.</summary>
public static class ParserFactory
{
    public static readonly IReadOnlyList<(string Id, string DisplayName)> Available =
    [
        ("auto", "Automatic detection"),
        (PlainTextParser.ParserId, "Plain text (timestamp / level)"),
        (JsonLinesParser.ParserId, "JSON Lines / NDJSON"),
        (CsvParser.ParserId, "CSV"),
    ];

    public static IRecordParser Create(FormatDetection detection, string? recordStartPattern)
    {
        var custom = string.IsNullOrWhiteSpace(recordStartPattern)
            ? null
            : new Regex(recordStartPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        return detection.ParserId switch
        {
            JsonLinesParser.ParserId => new JsonLinesParser(),
            CsvParser.ParserId => new CsvParser(),
            _ => new PlainTextParser(detection.HeaderMode, custom),
        };
    }
}
