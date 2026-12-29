using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Rules;
using LogDetective.Domain.Sequences;

namespace LogDetective.Infrastructure.Tests.Quality;

/// <summary>Two classes with the same cases, so the test runner can work on both at once.</summary>
public abstract class QualityRuleTests : IDisposable
{
    private readonly QualityLab _lab = new();

    public void Dispose() => _lab.Dispose();

    public static TheoryData<string> RuleIds => [.. BuiltInRules.All.Select(r => r.Info.Id)];

    private protected async Task<RuleOutcome> RunAsync(string ruleId, bool isBad)
    {
        var test = Assert.Single(RuleCases.All, c => c.RuleId == ruleId);

        var request = QualityLab.Request(test.Profile, [.. (isBad ? test.Bad : test.Good).Select(s => _lab.Source(s.Key, s.Value))]);
        if (ruleId == "RDY-009")
        {
            var pattern = new SequencePattern { Id = "p", Name = "Shipping", Definition = "SEQUENCE BY correlation_id WITHIN 5s \"received\" THEN \"shipped\" FIND ANY" };
            request = request with { Workspace = request.Workspace with { SequencePatterns = [pattern] } };
        }

        var analysis = await _lab.Analyzer.AnalyzeAsync(request, null, CancellationToken.None);
        Assert.DoesNotContain(analysis.Rules, r => r.Status is RuleStatus.Failed or RuleStatus.Evaluated);
        return Assert.Single(analysis.Rules, r => r.RuleId == ruleId);
    }

    private protected static string Describe(RuleOutcome outcome) =>
        $"{outcome.Status} {outcome.Affected}/{outcome.Applicable} {outcome.Reason} {string.Join("; ", outcome.Notes)}";
}

public class QualityRuleFindingTests : QualityRuleTests
{
    [Theory]
    [MemberData(nameof(RuleIds))]
    public async Task Rule_finds_its_problem_and_shows_evidence(string ruleId)
    {
        var outcome = await RunAsync(ruleId, isBad: true);

        Assert.True(outcome.IsFinding, Describe(outcome));
        Assert.InRange(outcome.Affected, 1, outcome.Applicable);
        Assert.NotEmpty(outcome.Services);
        Assert.All(outcome.Evidence, e => Assert.False(string.IsNullOrEmpty(e.RecordId)));
        // Rules about fields and identifiers name them in the notes; the others lead to records.
        Assert.True(outcome.Evidence.Count > 0 || outcome.Notes.Count > 0, Describe(outcome));
        Assert.True(outcome.Evidence.Count > 0 || outcome.Unit is "fields" or "services" or "identifiers", Describe(outcome));
    }
}

public class QualityRulePassingTests : QualityRuleTests
{
    [Theory]
    [MemberData(nameof(RuleIds))]
    public async Task Rule_accepts_good_logs(string ruleId)
    {
        var outcome = await RunAsync(ruleId, isBad: false);

        Assert.True(outcome.Status == RuleStatus.Passed, Describe(outcome));
    }

    [Fact]
    public void Every_rule_has_exactly_one_case()
    {
        Assert.Equal(BuiltInRules.All.Select(r => r.Info.Id).Order(), RuleCases.All.Select(c => c.RuleId).Order());
    }

    [Fact]
    public void Descriptions_are_complete_and_consistent()
    {
        var infos = BuiltInRules.All.Select(r => r.Info).ToList();
        var ids = infos.Select(i => i.Id).ToHashSet();

        Assert.Equal(infos.Count, ids.Count);
        Assert.Equal(infos.Count, infos.Select(i => i.Title).Distinct().Count());
        Assert.All(infos, i =>
        {
            Assert.Matches("^[A-Z]{3,4}-[0-9]{3}$", i.Id);
            Assert.All(new[] { i.Title, i.Description, i.Applicability, i.Impact, i.Recommendation, i.Verification, i.UnavailableReason }, t => Assert.False(string.IsNullOrWhiteSpace(t)));
            Assert.True(i.Limit > i.Tolerated && i.Weight > 0 && i.Ceiling is > 0 and <= 100, i.Id);
            Assert.All(i.Related, r => Assert.True(ids.Contains(r), $"{i.Id} refers to {r}"));
            Assert.DoesNotContain(i.Id, i.Related);
            Assert.Equal(i.AllSettings.Count, i.AllSettings.Select(s => s.Key).Distinct().Count());
        });
    }
}
