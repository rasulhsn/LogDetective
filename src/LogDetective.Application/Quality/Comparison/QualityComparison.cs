using LogDetective.Application.Quality.Scoring;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality;

public enum RuleChangeKind
{
    /// <summary>A finding now that was no finding before.</summary>
    New = 0,

    /// <summary>A finding in both results; a larger share is affected now.</summary>
    Worse,

    Better,

    /// <summary>A finding before; checked again without a finding.</summary>
    Resolved,

    /// <summary>A finding in both results without a clear difference.</summary>
    Unchanged,

    /// <summary>Checked only in the second result.</summary>
    NowChecked,

    /// <summary>Checked only in the first result. This is not an improvement.</summary>
    NoLongerChecked,
}

/// <param name="Before">Null when the rule did not exist.</param>
/// <param name="PointsChange">Change of the points that the rule costs; positive when it costs less now.</param>
/// <param name="IsComparable">False when the two results used different versions of the rule.</param>
public sealed record RuleChange(string RuleId, string Title, QualityCategory Category, QualitySeverity Severity, RuleChangeKind Kind, RuleOutcome? Before, RuleOutcome? After, double PointsChange, bool IsComparable);

public sealed record CategoryChange(QualityCategory Category, double? Before, double? After)
{
    public double? Difference => After - Before;
}

/// <summary>Differences between two results. The first one is the older or the reference.</summary>
public sealed record QualityComparison
{
    public required QualityAnalysis Before { get; init; }

    public required QualityAnalysis After { get; init; }

    public IReadOnlyList<CategoryChange> Categories { get; init; } = [];

    /// <summary>Rules that are or were a finding, and rules that are checked in only one of the results.</summary>
    public IReadOnlyList<RuleChange> Rules { get; init; } = [];

    /// <summary>Reasons why the numbers may differ although the logs do not.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Null when one of the results has no score.</summary>
    public double? ScoreChange => After.Score.Value - Before.Score.Value;

    public double CoverageChange => After.Score.Coverage - Before.Score.Coverage;

    public int CountOf(RuleChangeKind kind) => Rules.Count(r => r.Kind == kind);
}

public static class QualityComparer
{
    /// <summary>A share must change by this part of itself; smaller changes are not worth attention.</summary>
    public const double SmallestChange = 0.1;

    /// <summary>
    /// Distance in standard errors (two-proportion test) from which on a difference counts. Chance alone causes a larger one in
    /// about 1 of 100 cases.
    /// </summary>
    public const double SmallestDistance = 2.58;

    /// <param name="differByIntent">The user chose to compare different scopes, for example two services.</param>
    public static QualityComparison Compare(QualityAnalysis before, QualityAnalysis after, bool differByIntent = false)
    {
        var old = before.Rules.ToDictionary(r => r.RuleId, StringComparer.OrdinalIgnoreCase);
        var current = after.Rules.ToDictionary(r => r.RuleId, StringComparer.OrdinalIgnoreCase);
        var changes = old.Keys.Union(current.Keys, StringComparer.OrdinalIgnoreCase)
            .Select(id => Change(old.GetValueOrDefault(id), current.GetValueOrDefault(id)))
            .OfType<RuleChange>()
            .OrderBy(c => c.Kind).ThenByDescending(c => c.Severity).ThenByDescending(c => Math.Abs(c.PointsChange)).ThenBy(c => c.RuleId, StringComparer.Ordinal).ToList();
        return new QualityComparison
        {
            Before = before, After = after, Rules = changes, Warnings = WarningsOf(before, after, differByIntent).ToList(),
            Categories = Enum.GetValues<QualityCategory>().Select(c => new CategoryChange(c, ScoreOf(before, c), ScoreOf(after, c))).ToList(),
        };
    }

    private static double? ScoreOf(QualityAnalysis analysis, QualityCategory category) => analysis.Score.Categories.FirstOrDefault(c => c.Category == category)?.Score;

    private static RuleChange? Change(RuleOutcome? before, RuleOutcome? after)
    {
        var (wasChecked, isChecked) = (IsChecked(before), IsChecked(after));
        RuleChangeKind? kind = (wasChecked, isChecked) switch
        {
            (false, false) => null,
            (true, false) => RuleChangeKind.NoLongerChecked,
            (false, true) => after!.IsFinding ? RuleChangeKind.New : RuleChangeKind.NowChecked,
            _ => (before!.IsFinding, after!.IsFinding) switch
            {
                (false, false) => null,
                (false, true) => RuleChangeKind.New,
                (true, false) => RuleChangeKind.Resolved,
                _ => IsDifferent(before, after) ? after.Share > before.Share ? RuleChangeKind.Worse : RuleChangeKind.Better : RuleChangeKind.Unchanged,
            },
        };
        var latest = after ?? before!;
        return kind is null ? null : new RuleChange(
            latest.RuleId, latest.Title, latest.Category, latest.Severity, kind.Value, before, after,
            (before?.PointsLost ?? 0) - (after?.PointsLost ?? 0), before is null || after is null || before.RuleVersion == after.RuleVersion);
    }

    private static bool IsChecked(RuleOutcome? outcome) => outcome?.Status is RuleStatus.Finding or RuleStatus.Passed;

    private static bool IsDifferent(RuleOutcome before, RuleOutcome after)
    {
        var (a, b) = (before.Share, after.Share);
        var difference = Math.Abs(a - b);
        if (difference == 0 || difference < SmallestChange * Math.Max(a, b))
        {
            return false;
        }

        var common = (double)(before.Affected + after.Affected) / (before.Applicable + after.Applicable);
        var error = Math.Sqrt(common * (1 - common) * ((1.0 / before.Applicable) + (1.0 / after.Applicable)));
        return error == 0 || difference / error >= SmallestDistance;
    }

    private static IEnumerable<string> WarningsOf(QualityAnalysis before, QualityAnalysis after, bool differByIntent)
    {
        if (before.ProfileFingerprint != after.ProfileFingerprint)
        {
            yield return before.ProfileName == after.ProfileName
                ? $"The profile {after.ProfileName} was changed between the two results. Scores and findings depend on it, so a difference does not have to come from the logs."
                : $"The results use different profiles ({before.ProfileName} and {after.ProfileName}). Scores and findings depend on the profile, so a difference does not have to come from the logs.";
        }

        if (before.AnalyzerVersion != after.AnalyzerVersion)
        {
            yield return $"The results were calculated by different versions of the analysis ({before.AnalyzerVersion} and {after.AnalyzerVersion}). Scores are not directly comparable.";
        }

        var versions = after.Rules.ToDictionary(r => r.RuleId, r => r.RuleVersion, StringComparer.OrdinalIgnoreCase);
        var changed = before.Rules.Where(r => versions.TryGetValue(r.RuleId, out var version) && version != r.RuleVersion).Select(r => r.RuleId).ToList();
        if (changed.Count > 0)
        {
            yield return $"These rules judge differently since the first result: {string.Join(", ", changed)}. Their changes do not have to come from the logs.";
        }

        var known = before.Rules.Select(r => r.RuleId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (known.Count > 0 && versions.Count > 0 && !known.SetEquals(versions.Keys))
        {
            yield return "The results do not have the same rules. Rules that exist in only one of them cannot be compared.";
        }

        if (before.Scope.Mode != after.Scope.Mode)
        {
            yield return $"The results were read differently ({QualityNames.Of(before.Scope.Mode).ToLowerInvariant()} and {QualityNames.Of(after.Scope.Mode).ToLowerInvariant()}). A part of the records can have other shares than all of them.";
        }

        if (!differByIntent)
        {
            if (!before.Scope.Sources.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(after.Scope.Sources.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase))
            {
                yield return $"The results cover different sources ({NamesOf(before)} and {NamesOf(after)}).";
            }

            if (!string.Equals(before.Scope.Service, after.Scope.Service, StringComparison.OrdinalIgnoreCase) || !string.Equals(before.Scope.Version, after.Scope.Version, StringComparison.OrdinalIgnoreCase))
            {
                yield return $"The results cover different parts of the records ({before.Scope.Description} and {after.Scope.Description}).";
            }
        }

        foreach (var (analysis, name) in new[] { (before, "first"), (after, "second") })
        {
            if (!analysis.IsComplete)
            {
                yield return $"The {name} result is not complete. Findings can be missing there.";
            }

            if (analysis.Score.Value is null)
            {
                yield return $"The {name} result has no score. {analysis.Score.Remark}";
            }
        }

        if (Period(before) is { } a && Period(after) is { } b && a > TimeSpan.Zero && b > TimeSpan.Zero && (a / b > 3 || b / a > 3))
        {
            yield return "The periods differ much in length. Rules about volume, repetition and storms react to that.";
        }
    }

    private static TimeSpan? Period(QualityAnalysis analysis) => analysis.Volume.Last - analysis.Volume.First;

    private static string NamesOf(QualityAnalysis analysis) =>
        analysis.Scope.Sources.Count switch { 0 => "none", <= 3 => string.Join(", ", analysis.Scope.Sources), var n => $"{n} sources" };
}
