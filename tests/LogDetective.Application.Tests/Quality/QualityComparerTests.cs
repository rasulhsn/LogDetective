using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Tests.Quality;

public class QualityComparerTests
{
    private static QualityAnalysis Result(double? score, params RuleOutcome[] rules) => new()
    {
        ProfileId = "p", ProfileName = "P", ProfileFingerprint = "f", IsComplete = true, Records = 1_000, Rules = rules,
        Scope = new AnalyzedScope { Description = "all", Sources = ["a"], Mode = QualityMode.Full },
        Score = new QualityScore { Value = score, Coverage = 0.9, Categories = [new CategoryScore(QualityCategory.Time, score, 10, 100, 0, 1, 1, 0, false)] },
    };

    private static RuleOutcome Rule(string id, RuleStatus status, long affected = 0, long applicable = 1_000, double lost = 0, int version = 1) =>
        new() { RuleId = id, Title = id, Status = status, Affected = affected, Applicable = applicable, PointsLost = lost, RuleVersion = version };

    private static RuleOutcome Bad(string id, long affected, double lost = 1) => Rule(id, RuleStatus.Finding, affected, lost: lost);

    private static RuleChangeKind? Kind(RuleOutcome before, RuleOutcome after) => QualityComparer.Compare(Result(80, before), Result(80, after)).Rules.SingleOrDefault()?.Kind;

    [Fact]
    public void Changes_of_a_rule_are_named_by_what_was_checked()
    {
        Assert.Equal(RuleChangeKind.New, Kind(Rule("R", RuleStatus.Passed), Bad("R", 100)));
        Assert.Equal(RuleChangeKind.New, Kind(Rule("R", RuleStatus.NotApplicable), Bad("R", 100)));
        Assert.Equal(RuleChangeKind.Resolved, Kind(Bad("R", 100), Rule("R", RuleStatus.Passed)));
        Assert.Equal(RuleChangeKind.Worse, Kind(Bad("R", 100), Bad("R", 300)));
        Assert.Equal(RuleChangeKind.Better, Kind(Bad("R", 300), Bad("R", 100)));
        Assert.Equal(RuleChangeKind.NowChecked, Kind(Rule("R", RuleStatus.Unavailable), Rule("R", RuleStatus.Passed)));
        Assert.Null(Kind(Rule("R", RuleStatus.Passed), Rule("R", RuleStatus.Passed)));
    }

    [Theory]
    [InlineData(RuleStatus.NotApplicable)]
    [InlineData(RuleStatus.Unavailable)]
    [InlineData(RuleStatus.Disabled)]
    public void A_finding_that_is_not_checked_any_more_is_not_resolved(RuleStatus status) =>
        Assert.Equal(RuleChangeKind.NoLongerChecked, Kind(Bad("R", 100), Rule("R", status)));

    [Fact]
    public void Differences_that_chance_explains_are_no_change()
    {
        // 30 or 38 of 1,000 is more than 10 % apart, but well within what chance does; 3,000 or 3,800 of 100,000 is not.
        Assert.Equal(RuleChangeKind.Unchanged, Kind(Bad("R", 30), Bad("R", 38)));
        Assert.Equal(RuleChangeKind.Worse, Kind(Rule("R", RuleStatus.Finding, 3_000, 100_000), Rule("R", RuleStatus.Finding, 3_800, 100_000)));

        // Significant because of the many records, but only by 5 %.
        Assert.Equal(RuleChangeKind.Unchanged, Kind(Rule("R", RuleStatus.Finding, 400_000, 1_000_000), Rule("R", RuleStatus.Finding, 420_000, 1_000_000)));
        Assert.Equal(RuleChangeKind.Unchanged, Kind(Bad("R", 1_000), Bad("R", 1_000)));
    }

    [Fact]
    public void Score_and_points_are_compared()
    {
        var comparison = QualityComparer.Compare(Result(70, Bad("A", 500, 20), Bad("B", 100, 10)), Result(85, Bad("A", 100, 5), Bad("B", 100, 10)));
        Assert.Equal(15, comparison.ScoreChange);
        Assert.Equal(15, comparison.Categories.Single(c => c.Category == QualityCategory.Time).Difference);
        Assert.Equal((RuleChangeKind.Better, 15d), (comparison.Rules[0].Kind, comparison.Rules[0].PointsChange));
        Assert.Equal(1, comparison.CountOf(RuleChangeKind.Unchanged));
        Assert.Empty(comparison.Warnings);
        Assert.Null(QualityComparer.Compare(Result(null), Result(80)).ScoreChange);
    }

    [Fact]
    public void Everything_that_makes_results_incomparable_is_reported()
    {
        var before = Result(80, Rule("A", RuleStatus.Passed), Rule("B", RuleStatus.Passed));
        void Warns(QualityAnalysis after, string text) => Assert.Contains(QualityComparer.Compare(before, after).Warnings, w => w.Contains(text, StringComparison.Ordinal));

        Warns(before with { ProfileFingerprint = "g", ProfileName = "Q" }, "different profiles (P and Q)");
        Warns(before with { ProfileFingerprint = "g" }, "was changed between");
        Warns(before with { AnalyzerVersion = "9" }, "different versions of the analysis");
        Warns(before with { Rules = [Rule("A", RuleStatus.Passed, version: 2), Rule("B", RuleStatus.Passed)] }, "judge differently since the first result: A.");
        Warns(before with { Rules = [Rule("A", RuleStatus.Passed)] }, "do not have the same rules");
        Warns(before with { Scope = before.Scope with { Mode = QualityMode.Quick } }, "read differently");
        Warns(before with { Scope = before.Scope with { Sources = ["b"] } }, "different sources (a and b)");
        Warns(before with { Scope = before.Scope with { Service = "pay", Description = "service pay" } }, "different parts");
        Warns(before with { IsComplete = false }, "second result is not complete");
        Assert.Empty(QualityComparer.Compare(before, before with { Scope = before.Scope with { Service = "pay", Sources = ["b"] } }, differByIntent: true).Warnings);
        Assert.False(QualityComparer.Compare(Result(1, Bad("A", 1)), Result(1, Rule("A", RuleStatus.Finding, 500, version: 2))).Rules[0].IsComparable);
    }
}
