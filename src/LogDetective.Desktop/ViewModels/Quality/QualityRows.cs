using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Desktop.Controls.Charts;
using LogDetective.Desktop.Converters;
using LogDetective.Domain.Quality;

namespace LogDetective.Desktop.ViewModels.Quality;

/// <summary>A rule in a list, for all services or for one of them.</summary>
public sealed class QualityRuleRow(RuleOutcome outcome, string? service)
{
    private readonly AffectedCount? _own = service is null ? null : outcome.Services.FirstOrDefault(s => s.Name.Equals(service, StringComparison.OrdinalIgnoreCase));

    public RuleOutcome Outcome => outcome;

    public string RuleId => outcome.RuleId;

    public string Title => outcome.Title;

    public string Category => QualityNames.Of(outcome.Category);

    public string Severity => outcome.Severity.ToString();

    public QualitySeverity SeverityOrder => outcome.Severity;

    public StatusKind Kind => outcome.IsFinding ? QualityFormat.KindOf(outcome.Severity) : StatusKind.Neutral;

    public string Service => service ?? outcome.Services.Where(s => s.Affected > 0).OrderByDescending(s => s.Affected).ToList() switch
    {
        [] => "—",
        [var one] => one.Name,
        [var first, .. var others] => $"{first.Name} +{others.Count}",
    };

    public string ServiceNames => string.Join(Environment.NewLine, outcome.Services.Where(s => s.Affected > 0).OrderByDescending(s => s.Affected).Take(20).Select(s => $"{s.Name}: {s.Affected:N0} of {s.Applicable:N0}"));

    public long Affected => _own?.Affected ?? outcome.Affected;

    public long Applicable => _own?.Applicable ?? outcome.Applicable;

    public double Share => _own?.Share ?? outcome.Share;

    public string AffectedText => IsMeasured ? QualityFormat.Count(Affected, outcome.IsEstimated) : "—";

    public string ShareText => IsMeasured && Applicable > 0 ? QualityFormat.Percent(Share) : "—";

    public string Confidence => IsMeasured ? outcome.Confidence.ToString() : "—";

    public QualityConfidence ConfidenceOrder => outcome.Confidence;

    public double PointsLost => outcome.PointsLost;

    public string ImpactText => outcome.IsFinding && outcome.PointsLost > 0 ? "−" + QualityFormat.Points(outcome.PointsLost) : "0";

    public string ScoreText => QualityFormat.Score(outcome.Score);

    public double ScoreOrder => outcome.Score ?? -1;

    public string Status => QualityNames.Of(outcome.Status);

    public RuleStatus StatusOrder => outcome.Status;

    /// <summary>What the numbers mean, for the pointer and for screen readers.</summary>
    public string Tip => outcome.Reason ?? outcome.Observation ?? (IsMeasured ? $"{Affected:N0} of {Applicable:N0} {outcome.Unit}" : Status);

    public override string ToString() => $"{RuleId} {Title}, {Severity}, {Status}";

    private bool IsMeasured => outcome.Status is RuleStatus.Finding or RuleStatus.Passed;
}

/// <summary>A label with a value, for example in the scope of an analysis.</summary>
public sealed record NamedText(string Name, string Text);

/// <summary>Bars that several sections show.</summary>
public static class QualityBars
{
    public static IReadOnlyList<BarItem> Categories(QualityScore score) => score.Categories.Select(c => new BarItem(QualityNames.Of(c.Category), c.Score, QualityFormat.Score(c.Score))
    {
        Key = c.Category, Kind = QualityFormat.KindOf(c.Score),
        Detail = c.Score is null
            ? c.Weight == 0 ? "The profile leaves this category out" : "No check of this category counts"
            : $"{CountedConverter.Of(c.Findings, "finding")}, {QualityFormat.Points(c.Points)} % of the score, costs {QualityFormat.Points(c.PointsLost)} points" + (c.IsLimited ? ". Limited to 50 by a critical finding" : string.Empty),
    }).ToList();

    public static IReadOnlyList<BarItem> Severities(IEnumerable<RuleOutcome> findings)
    {
        var counts = findings.CountBy(f => f.Severity).ToDictionary();
        return Enum.GetValues<QualitySeverity>().Reverse().Select(s => new BarItem(s.ToString(), counts.GetValueOrDefault(s), counts.GetValueOrDefault(s).ToString("N0"))
        {
            Key = s, Kind = QualityFormat.KindOf(s), Detail = CountedConverter.Of(counts.GetValueOrDefault(s), "finding"),
        }).ToList();
    }

    public static IReadOnlyList<BarItem> Affected(IEnumerable<AffectedCount> counts, Func<string, string> name) =>
        counts.Where(c => c.Affected > 0).OrderByDescending(c => c.Affected).Take(20).Select(c => new BarItem(name(c.Name), c.Share * 100, $"{c.Affected:N0} · {QualityFormat.Percent(c.Share)}")
        {
            Key = c.Name, Detail = $"{c.Affected:N0} of {c.Applicable:N0}",
        }).ToList();
}
