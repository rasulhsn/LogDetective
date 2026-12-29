using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Tests.Quality;

/// <summary>The formula of docs/log-quality.md, calculated by hand for small examples.</summary>
public class QualityScorerTests
{
    private static readonly QualityProfile Profile = QualityProfiles.General with { MinimumSample = 20 };

    private readonly Dictionary<string, QualityRuleInfo> _rules = [];

    private RuleOutcome Rule(
        string id, QualityCategory category, long affected, long applicable = 100, double weight = 1, double tolerated = 0, double limit = 100, double ceiling = 100,
        QualitySeverity severity = QualitySeverity.Medium, RuleStatus status = RuleStatus.Evaluated, bool isHeuristic = false, bool isEstimated = false)
    {
        _rules[id] = new QualityRuleInfo
        {
            Id = id, Title = id, Description = "d", Category = category, Severity = severity, Applicability = "a", Impact = "i", Recommendation = "r", Verification = "v",
            Weight = weight, Tolerated = tolerated, Limit = limit, Ceiling = ceiling, IsHeuristic = isHeuristic,
        };
        return new RuleOutcome { RuleId = id, Title = id, Category = category, Severity = severity, Status = status, Applicable = applicable, Affected = affected, IsHeuristic = isHeuristic, IsEstimated = isEstimated };
    }

    private RuleOutcome[] Fine(int count = 5) => Enumerable.Range(0, count).Select(i => Rule($"FIN-{i}", (QualityCategory)i, 0)).ToArray();

    private (QualityScore Score, IReadOnlyList<RuleOutcome> Rules) Score(params RuleOutcome[] outcomes) => Score(Profile, outcomes);

    private (QualityScore Score, IReadOnlyList<RuleOutcome> Rules) Score(QualityProfile profile, params RuleOutcome[] outcomes)
    {
        var result = QualityScorer.Score(outcomes, _rules, profile, 1_000);
        if (result.Score.Value is { } value)
        {
            Assert.Equal(100, result.Rules.Sum(r => r.Points), 6);
            Assert.Equal(100 - value, result.Rules.Sum(r => r.PointsLost), 6);
            Assert.Equal(100 - value, result.Score.Categories.Sum(c => c.PointsLost), 6);
        }

        return result;
    }

    [Fact]
    public void Nothing_evaluated_is_no_perfect_score()
    {
        var (score, _) = Score();
        Assert.Null(score.Value);
        Assert.Equal(QualityGrade.InsufficientData, score.Grade);
        Assert.NotNull(score.Remark);

        var (notApplicable, _) = Score(Fine().Select(o => o with { Status = RuleStatus.NotApplicable }).ToArray());
        Assert.Null(notApplicable.Value);
    }

    [Fact]
    public void Logs_without_findings_score_100()
    {
        var (score, rules) = Score(Fine());
        Assert.Equal(100, score.Value);
        Assert.Equal(QualityGrade.A, score.Grade);
        Assert.Equal(1, score.Coverage);
        Assert.All(rules, r => Assert.Equal(RuleStatus.Passed, r.Status));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(10, 100)]
    [InlineData(20, 75)]
    [InlineData(30, 50)]
    [InlineData(50, 0)]
    [InlineData(90, 0)]
    public void Score_of_a_rule_falls_evenly_between_tolerated_share_and_limit(long affected, double expected)
    {
        var (_, rules) = Score([.. Fine(), Rule("X", QualityCategory.Noise, affected, tolerated: 10, limit: 50)]);
        var rule = Assert.Single(rules, r => r.RuleId == "X");
        Assert.Equal(expected, rule.Score!.Value, 6);
        Assert.Equal(affected > 10, rule.IsFinding);
    }

    [Fact]
    public void Weights_are_scaled_to_the_categories_that_were_checked()
    {
        // Time 10, Structure 15, Correlation 15, Errors 10, Severity 5: together 55 of 100.
        var (score, rules) = Score([.. Fine(4), Rule("X", QualityCategory.Severity, 50)]);
        Assert.Equal(100 * 5.0 / 55, rules.Single(r => r.RuleId == "X").Points, 6);
        Assert.Equal(100 - (100 * 5.0 / 55 * 0.5), score.Value!.Value, 6);
    }

    [Fact]
    public void Rules_that_do_not_apply_change_nothing()
    {
        var bad = Rule("X", QualityCategory.Time, 50);
        var without = Score([.. Fine(), bad]).Score;
        var with = Score([.. Fine(), bad, Rule("N", QualityCategory.Time, 0, 0, status: RuleStatus.NotApplicable), Rule("D", QualityCategory.Time, 0, 0, status: RuleStatus.Disabled)]).Score;
        Assert.Equal(without.Value, with.Value);
        Assert.Equal(1, with.Coverage);
        Assert.Equal(1, with.NotApplicable);
    }

    [Fact]
    public void Unavailable_checks_reduce_the_coverage_and_not_the_score()
    {
        var (score, rules) = Score([.. Fine(), Rule("U", QualityCategory.Readiness, 0, 0, status: RuleStatus.Unavailable)]);
        Assert.Equal(100, score.Value);
        Assert.Equal(1, score.Unavailable);
        Assert.Equal(55.0 / 65, score.Coverage, 6);
        Assert.Null(rules.Single(r => r.RuleId == "U").Score);
    }

    [Fact]
    public void Too_little_coverage_gives_no_score()
    {
        var (score, _) = Score([.. Fine(), .. Enumerable.Range(0, 5).SelectMany(c => Enumerable.Range(0, 3).Select(i => Rule($"U{c}{i}", (QualityCategory)c, 0, 0, status: RuleStatus.Unavailable)))]);
        Assert.Equal(0.25, score.Coverage, 6);
        Assert.Null(score.Value);
        Assert.Contains("25", score.Remark);
    }

    [Fact]
    public void One_noisy_rule_cannot_take_more_than_its_share()
    {
        var (score, rules) = Score([.. Fine(), Rule("X", QualityCategory.Time, 1_000_000, 1_000_000)]);
        var rule = rules.Single(r => r.RuleId == "X");
        Assert.Equal(rule.Points, rule.PointsLost, 6);
        Assert.Equal(100 - (100 * 10.0 / 55 / 2), score.Value!.Value, 6);
    }

    [Fact]
    public void Critical_finding_limits_category_and_grade()
    {
        var (score, rules) = Score([.. Fine(9), Rule("S", QualityCategory.Security, 1, 10_000, limit: 1, ceiling: 50, severity: QualitySeverity.Critical), .. Enumerable.Range(0, 9).Select(i => Rule($"G{i}", QualityCategory.Security, 0))]);
        var category = score.Categories.Single(c => c.Category == QualityCategory.Security);
        Assert.Equal(50, category.Score);
        Assert.True(category.IsLimited);
        Assert.Equal(1, score.Critical);
        Assert.True(score.Value > 90);
        Assert.Equal(QualityGrade.C, score.Grade);
        Assert.Contains("critical", score.Remark);
        Assert.Equal(7.5, rules.Single(r => r.RuleId == "S").PointsLost, 6);
    }

    [Fact]
    public void Critical_finding_in_few_records_still_limits_the_grade()
    {
        var (score, _) = Score([.. Fine(), Rule("S", QualityCategory.Security, 1, 3, severity: QualitySeverity.Critical)]);
        Assert.Equal(1, score.Critical);
        Assert.Equal(QualityGrade.C, score.Grade);
    }

    [Fact]
    public void Small_samples_are_shown_but_not_scored()
    {
        var (score, rules) = Score([.. Fine(), Rule("X", QualityCategory.Time, 19, 19)]);
        var rule = rules.Single(r => r.RuleId == "X");
        Assert.True(rule.IsFinding);
        Assert.Null(rule.Score);
        Assert.Contains("19", rule.NotScoredReason);
        Assert.Equal(100, score.Value);
        Assert.True(score.Coverage < 1);
    }

    [Fact]
    public void Profile_changes_weights_and_limits()
    {
        var bad = Rule("X", QualityCategory.Time, 50);
        var fine = Fine();
        var ignored = Score(Profile with { Weights = new Dictionary<QualityCategory, double> { [QualityCategory.Time] = 0 } }, [.. fine, bad]);
        Assert.Equal(100, ignored.Score.Value);
        Assert.Equal(0, ignored.Rules.Single(r => r.RuleId == "X").Points);

        var tolerant = Score(Profile.WithRule(new() { RuleId = "X", Values = new Dictionary<string, string> { ["tolerated"] = "60" } }), [.. fine, bad]);
        Assert.Equal(RuleStatus.Passed, tolerant.Rules.Single(r => r.RuleId == "X").Status);

        var heavy = Score(Profile.WithRule(new() { RuleId = "X", Weight = 3 }), [.. fine, bad]);
        Assert.True(heavy.Score.Value < Score([.. fine, bad]).Score.Value);
    }

    [Fact]
    public void Confidence_says_how_far_the_records_support_a_result()
    {
        var rules = Score([.. Fine(),
            Rule("FACT", QualityCategory.Time, 50, 1_000), Rule("GUESS", QualityCategory.Time, 50, 1_000, isHeuristic: true),
            Rule("ESTIMATE", QualityCategory.Time, 50, 1_000, isHeuristic: true, isEstimated: true), Rule("FEW", QualityCategory.Time, 25, 50)]).Rules.ToDictionary(r => r.RuleId, r => r.Confidence);
        Assert.Equal(QualityConfidence.High, rules["FACT"]);
        Assert.Equal(QualityConfidence.Medium, rules["GUESS"]);
        Assert.Equal(QualityConfidence.Low, rules["ESTIMATE"]);
        Assert.Equal(QualityConfidence.Medium, rules["FEW"]);
    }

    [Theory]
    [InlineData(100, QualityGrade.A)]
    [InlineData(90, QualityGrade.A)]
    [InlineData(89.99, QualityGrade.B)]
    [InlineData(80, QualityGrade.B)]
    [InlineData(70, QualityGrade.C)]
    [InlineData(60, QualityGrade.D)]
    [InlineData(59.99, QualityGrade.F)]
    [InlineData(0, QualityGrade.F)]
    public void Grades_begin_at_their_limits(double score, QualityGrade grade) => Assert.Equal(grade, QualityScorer.GradeOf(score));

    [Fact]
    public void Standard_weights_add_up_to_100() => Assert.Equal(100, QualityProfile.StandardWeights.Values.Sum());
}
