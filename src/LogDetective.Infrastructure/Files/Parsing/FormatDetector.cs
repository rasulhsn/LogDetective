using System.Text.Json;
using System.Text.RegularExpressions;
using LogDetective.Application.Common;

namespace LogDetective.Infrastructure.Files.Parsing;

public sealed record FormatDetection(string ParserId, double Confidence, bool HeaderMode, string Explanation)
{
    /// <summary>Below this confidence the result is a fallback that the user should confirm (FR-015).</summary>
    public const double ConfidenceThreshold = 0.6;

    public bool IsConfident => Confidence >= ConfidenceThreshold;
}

/// <summary>Inspects sample lines and suggests a parser. Never claims confidence it does not have.</summary>
public static class FormatDetector
{
    public const int SampleLines = 64;

    public static FormatDetection Detect(IReadOnlyList<string> sample, string? fileName)
    {
        var lines = sample.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (lines.Count == 0)
        {
            return new FormatDetection(PlainTextParser.ParserId, 0, false, "The file is empty.");
        }

        var extension = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();

        var json = ScoreJsonLines(lines);
        if (json >= 0.8)
        {
            return new FormatDetection(JsonLinesParser.ParserId, json, false, $"{json:P0} of sampled lines are JSON objects.");
        }

        var csv = ScoreCsv(lines, extension);
        if (csv >= 0.6)
        {
            return new FormatDetection(CsvParser.ParserId, csv, false, "Delimited columns with a header row.");
        }

        var (headerRatio, startCandidates) = ScoreHeaders(lines);
        if (headerRatio >= 0.6)
        {
            return new FormatDetection(PlainTextParser.ParserId, headerRatio, true,
                $"{headerRatio:P0} of record lines start with a timestamp or level.");
        }

        if (json >= 0.5)
        {
            return new FormatDetection(JsonLinesParser.ParserId, json, false,
                $"Only {json:P0} of sampled lines are JSON objects; invalid lines are kept as malformed records.");
        }

        return new FormatDetection(PlainTextParser.ParserId, Math.Max(0.3, headerRatio), headerRatio >= 0.3 && startCandidates > 0,
            "No known structure was detected; each line is treated as a record. Choose a parser in the source settings if the result looks wrong.");
    }

    private static double ScoreJsonLines(List<string> lines)
    {
        var ok = 0;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith('{'))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    ok++;
                }
            }
            catch (JsonException)
            {
            }
        }

        return (double)ok / lines.Count;
    }

    private static double ScoreCsv(List<string> lines, string extension)
    {
        if (lines.Count < 2)
        {
            return 0;
        }

        var delimiter = CsvParser.DetectDelimiter(lines[0]);
        var header = CsvParser.Split(lines[0], delimiter);
        if (header.Count < 2)
        {
            return 0;
        }

        var known = header.Count(h => FieldAliases.Suggest(h.Trim()) is not null);
        var consistent = lines.Skip(1).Take(20).Count(l => CsvParser.Split(l, delimiter).Count == header.Count);
        var consistency = (double)consistent / Math.Min(20, lines.Count - 1);

        var score = consistency * 0.5 + Math.Min(known, 3) * 0.15;
        if (extension is ".csv" or ".tsv")
        {
            score += 0.2;
        }

        // A header row should not itself look like a log line.
        if (Regex.IsMatch(lines[0], @"^\[?\d{4}-\d{2}-\d{2}"))
        {
            score -= 0.5;
        }

        return Math.Clamp(score, 0, 1);
    }

    private static (double Ratio, int Candidates) ScoreHeaders(List<string> lines)
    {
        var candidates = 0;
        var withHeader = 0;
        foreach (var line in lines)
        {
            if (ExceptionExtractor.IsContinuationLine(line))
            {
                continue;
            }

            candidates++;
            if (PlainTextParser.HasHeader(line))
            {
                withHeader++;
            }
        }

        return (candidates == 0 ? 0 : (double)withHeader / candidates, candidates);
    }
}
