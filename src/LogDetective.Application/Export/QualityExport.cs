using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogDetective.Application.Quality;

namespace LogDetective.Application.Export;

/// <summary>Writes the result of a log quality analysis for other programs.</summary>
public static class QualityExport
{
    /// <summary>Raised when a reader of the old form would misunderstand the new one.</summary>
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() },
    };

    private static readonly string[] Columns =
    [
        "Rule", "RuleVersion", "Severity", "Finding", "Category", "Status", "Affected", "Applicable", "Unit", "AffectedPercent", "Estimated", "Confidence", "RuleScore", "PointsLost",
        "Services", "Sources", "Observation", "Recommendation", "Profile", "AnalyzedAt",
    ];

    public static Task WriteJsonAsync(QualityAnalysis analysis, IReadOnlyDictionary<string, QualityRuleInfo> rules, DateTimeOffset now, Stream output, CancellationToken cancellationToken) =>
        JsonSerializer.SerializeAsync(output, new
        {
            Format = "log-quality", FormatVersion, ExportedAt = now, Analysis = analysis,
            Advice = analysis.Findings.Select(f => rules.GetValueOrDefault(f.RuleId)).OfType<QualityRuleInfo>()
                .Select(r => new { RuleId = r.Id, r.Description, r.Applicability, r.Impact, r.Recommendation, r.Verification, Reference = r.Reference?.Url }).ToList(),
        }, Options, cancellationToken);

    /// <summary>One line per finding.</summary>
    public static async Task WriteCsvAsync(
        QualityAnalysis analysis, IEnumerable<RuleOutcome> outcomes, IReadOnlyDictionary<string, QualityRuleInfo> rules, Func<string, string> sourceName, Stream output, CancellationToken cancellationToken)
    {
        // With a byte order mark, so that spreadsheets recognise UTF-8.
        await using var writer = new StreamWriter(output, new UTF8Encoding(true), 64 * 1024, leaveOpen: true);
        await writer.WriteLineAsync(string.Join(",", Columns));
        foreach (var r in outcomes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string?[] values =
            [
                r.RuleId, Text(r.RuleVersion), r.Severity.ToString(), r.Title, QualityNames.Of(r.Category), QualityNames.Of(r.Status), Text(r.Affected), Text(r.Applicable), r.Unit,
                Text(Math.Round(r.Share * 100, 4)), r.IsEstimated ? "yes" : "no", r.Confidence.ToString(), r.Score is { } s ? Text(Math.Round(s, 2)) : null, Text(Math.Round(r.PointsLost, 3)),
                Counts(r.Services, n => n), Counts(r.Sources, sourceName), r.Observation, rules.GetValueOrDefault(r.RuleId)?.Recommendation, analysis.ProfileName,
                analysis.StartedAt.ToString("O", CultureInfo.InvariantCulture),
            ];
            await writer.WriteLineAsync(string.Join(",", values.Select(LogExportService.EscapeCsv)));
        }
    }

    private static string Text(IFormattable value) => value.ToString(null, CultureInfo.InvariantCulture);

    private static string Counts(IReadOnlyList<AffectedCount> counts, Func<string, string> name) =>
        string.Join("; ", counts.Where(c => c.Affected > 0).Select(c => $"{name(c.Name)}: {Text(c.Affected)}/{Text(c.Applicable)}"));
}
