using LogDetective.Application.Detection;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality.Scoring;

/// <summary>Limits of the calculation. They are part of its documentation, see docs/log-quality.md.</summary>
public static class ScoringLimits
{
    /// <summary>Best score of a category with a critical finding.</summary>
    public const double CategoryWithCritical = 50;

    /// <summary>Best grade with a critical finding.</summary>
    public const QualityGrade GradeWithCritical = QualityGrade.C;

    /// <summary>Smallest share of the applicable checks that must have been possible.</summary>
    public const double SmallestCoverage = 0.4;

    /// <summary>Smallest number of rules that count.</summary>
    public const int SmallestRules = 5;

    /// <summary>Smallest share of the records whose format was understood.</summary>
    public const double SmallestUnderstood = 0.5;
}

/// <summary>
/// Calculates scores from counts. The same counts and the same profile always give the same result.
/// </summary>
/// <remarks>
/// <para>Rule: <c>score = 100 × (1 − (share − tolerated) / (limit − tolerated))</c>, kept between 0 and 100.</para>
/// <para>Category: the average of its rules, weighted by rule. Overall: the average of the categories, weighted by category.
/// Only rules that could be checked and have enough records take part, so the weights are always scaled to 100 %.</para>
/// </remarks>
public static class QualityScorer
{
    /// <param name="outcomes">Rules with their counts. Existing scores are replaced.</param>
    /// <param name="rules">Rules by id.</param>
    /// <param name="foreign">How many of the records have a format that was not understood.</param>
    public static (QualityScore Score, IReadOnlyList<RuleOutcome> Rules) Score(
        IReadOnlyList<RuleOutcome> outcomes, IReadOnlyDictionary<string, QualityRuleInfo> rules, QualityProfile profile, long records, long foreign = 0)
    {
        var judged = outcomes.Select(o => Judge(o, rules.GetValueOrDefault(o.RuleId), profile)).ToList();
        var scored = judged.Where(o => o.Score is not null).ToList();
        var categoryWeight = scored.Select(o => o.Category).Distinct().Sum(profile.WeightOf);
        var categories = new List<CategoryScore>();
        var result = new Dictionary<string, RuleOutcome>(StringComparer.OrdinalIgnoreCase);
        foreach (var category in Enum.GetValues<QualityCategory>())
        {
            var own = scored.Where(o => o.Category == category).ToList();
            var all = judged.Where(o => o.Category == category).ToList();
            var (findings, unavailable) = (all.Count(o => o.IsFinding), all.Count(o => o.Status is RuleStatus.Unavailable or RuleStatus.Failed));
            var weight = profile.WeightOf(category);
            if (own.Count == 0 || categoryWeight == 0)
            {
                categories.Add(new CategoryScore(category, null, weight, 0, 0, 0, findings, unavailable, false));
                continue;
            }

            var points = 100 * weight / categoryWeight;
            var ruleWeight = own.Sum(o => o.Weight);
            var lost = own.ToDictionary(o => o.RuleId, o => o.Weight / ruleWeight * (100 - o.Score!.Value));
            var score = 100 - lost.Values.Sum();
            var critical = own.Where(o => o.IsCritical).ToList();
            var isLimited = critical.Count > 0 && score > ScoringLimits.CategoryWithCritical;
            if (isLimited)
            {
                // The points taken by the limit belong to the critical findings, so the contributions still add up.
                foreach (var finding in critical)
                {
                    lost[finding.RuleId] += (score - ScoringLimits.CategoryWithCritical) / critical.Count;
                }

                score = ScoringLimits.CategoryWithCritical;
            }

            foreach (var outcome in own)
            {
                result[outcome.RuleId] = outcome with { Points = points * outcome.Weight / ruleWeight, PointsLost = points * lost[outcome.RuleId] / 100 };
            }

            categories.Add(new CategoryScore(category, score, weight, points, points * (100 - score) / 100, own.Count, findings, unavailable, isLimited));
        }

        var final = judged.Select(o => result.GetValueOrDefault(o.RuleId, o)).ToList();
        return (Overall(final, categories, profile, records, foreign), final);
    }

    public static QualityGrade GradeOf(double score) => score switch
    {
        >= 90 => QualityGrade.A,
        >= 80 => QualityGrade.B,
        >= 70 => QualityGrade.C,
        >= 60 => QualityGrade.D,
        _ => QualityGrade.F,
    };

    /// <summary>Status, score and confidence of one rule.</summary>
    private static RuleOutcome Judge(RuleOutcome outcome, QualityRuleInfo? rule, QualityProfile profile)
    {
        if (rule is null || outcome.Status is not (RuleStatus.Evaluated or RuleStatus.Finding or RuleStatus.Passed))
        {
            return outcome with { Score = null, Points = 0, PointsLost = 0, Weight = profile.SettingsOf(outcome.RuleId)?.Weight ?? rule?.Weight ?? 0 };
        }

        var settings = profile.SettingsOf(rule.Id);
        var values = new DetectorValues(rule.AllSettings, settings?.Values);
        var tolerated = values.Number(QualityRuleInfo.ToleratedKey) / 100;
        var limit = values.Number(QualityRuleInfo.LimitKey) / 100;
        var isFinding = outcome.Affected > 0 && outcome.Share > tolerated;
        var score = !isFinding ? 100 : limit <= tolerated ? 0 : 100 * (1 - Math.Clamp((outcome.Share - tolerated) / (limit - tolerated), 0, 1));
        score = isFinding ? Math.Min(score, rule.Ceiling) : score;
        var weight = settings?.Weight ?? rule.Weight;

        // Whole services, sources or fields are few by nature; the sample is what they were derived from.
        var isSmall = rule.Unit is "records" or "operations" && outcome.Applicable < profile.MinimumSample;
        var confidence = (rule.IsHeuristic ? QualityConfidence.Medium : QualityConfidence.High) -
                         (outcome.IsEstimated ? 1 : 0) - (rule.Unit is "records" or "operations" && outcome.Applicable < 5 * profile.MinimumSample ? 1 : 0);
        return outcome with
        {
            Status = isFinding ? RuleStatus.Finding : RuleStatus.Passed,
            Score = isSmall || weight <= 0 ? null : score,
            NotScoredReason = isSmall ? $"Only {outcome.Applicable:N0} {rule.Unit} apply; the profile asks for {profile.MinimumSample:N0}." : weight <= 0 ? "The weight of the rule is 0." : null,
            Weight = weight, Points = 0, PointsLost = 0,
            Confidence = confidence < QualityConfidence.Low ? QualityConfidence.Low : confidence,
        };
    }

    private static QualityScore Overall(IReadOnlyList<RuleOutcome> outcomes, IReadOnlyList<CategoryScore> categories, QualityProfile profile, long records, long foreign)
    {
        var scored = outcomes.Where(o => o.Score is not null).ToList();
        var possible = scored.Sum(Importance);
        var wanted = possible + outcomes.Where(o => o.Status is RuleStatus.Unavailable or RuleStatus.Failed || (o.Score is null && o.NotScoredReason is not null)).Sum(Importance);
        var coverage = wanted == 0 ? 0 : possible / wanted;
        var critical = outcomes.Count(o => o.IsCritical);
        var result = new QualityScore
        {
            Coverage = coverage, Critical = critical, Findings = outcomes.Count(o => o.IsFinding), Scored = scored.Count, Categories = categories,
            Unavailable = outcomes.Count(o => o.Status is RuleStatus.Unavailable or RuleStatus.Failed), NotApplicable = outcomes.Count(o => o.Status == RuleStatus.NotApplicable),
            Confidence = ConfidenceOf(scored),
        };
        var problem = records < profile.MinimumSample ? $"Only {records:N0} records were analyzed; the profile asks for at least {profile.MinimumSample:N0}."
            : records - foreign < ScoringLimits.SmallestUnderstood * records ? $"The format of {foreign:N0} of {records:N0} records was not understood. Check the type and the format of the source."
            : scored.Count < ScoringLimits.SmallestRules ? $"Only {scored.Count} checks could be scored."
            : coverage < ScoringLimits.SmallestCoverage ? $"Only {coverage:P0} of the checks that apply could be carried out."
            : null;
        if (problem is not null)
        {
            return result with { Remark = problem };
        }

        var value = Math.Clamp(100 - categories.Sum(c => c.PointsLost), 0, 100);
        var grade = GradeOf(value);
        var isLimited = critical > 0 && grade > ScoringLimits.GradeWithCritical;
        return result with
        {
            Value = value, Grade = isLimited ? ScoringLimits.GradeWithCritical : grade,
            Remark = isLimited ? $"The grade is limited to {ScoringLimits.GradeWithCritical} because of {(critical == 1 ? "a critical finding" : $"{critical} critical findings")}." : null,
        };

        double Importance(RuleOutcome outcome)
        {
            var sum = outcomes.Where(o => o.Category == outcome.Category && o.Status is not (RuleStatus.Disabled or RuleStatus.NotApplicable)).Sum(o => o.Weight);
            return sum <= 0 ? 0 : profile.WeightOf(outcome.Category) * outcome.Weight / sum;
        }
    }

    private static QualityConfidence ConfidenceOf(List<RuleOutcome> scored)
    {
        var weight = scored.Sum(o => o.Points);
        var average = weight == 0 ? 0 : scored.Sum(o => o.Points * o.Confidence switch { QualityConfidence.High => 1, QualityConfidence.Medium => 0.6, _ => 0.3 }) / weight;
        return average >= 0.85 ? QualityConfidence.High : average >= 0.55 ? QualityConfidence.Medium : QualityConfidence.Low;
    }
}
