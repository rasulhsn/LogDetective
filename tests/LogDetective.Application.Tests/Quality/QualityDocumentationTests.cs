using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Rules;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Tests.Quality;

/// <summary>The documentation of the quality analysis follows the code: rules, profiles, weights and the example of a profile.</summary>
public sealed partial class QualityDocumentationTests
{
    private const string WriteVariable = "LOGDETECTIVE_WRITE_DOCS";

    private static readonly string Docs = Path.Combine(DocumentationTests.Root, "docs");
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    [Fact]
    public void The_catalog_shows_the_rules_and_profiles_of_the_application()
    {
        var path = Path.Combine(Docs, "quality-rules.md");
        var expected = Catalog();
        if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
        {
            File.WriteAllText(path, expected);
        }

        Assert.True(File.Exists(path) && File.ReadAllText(path).ReplaceLineEndings("\n") == expected, $"docs/quality-rules.md is out of date. Set {WriteVariable}=1 and run this test to write it.");
    }

    [Fact]
    public void The_guide_names_the_real_numbers()
    {
        var guide = Guide();
        Assert.Equal(2, Regex.Count(guide, $@"\b{BuiltInRules.All.Count} rules\b"));
        Assert.All(QualityProfile.StandardWeights, w => Assert.Contains($"| {QualityNames.Of(w.Key)} | {w.Value.ToString(Culture)} |", guide, StringComparison.Ordinal));
        Assert.All(QualityProfiles.BuiltIn, p => Assert.Contains($"| {p.Name} |", guide, StringComparison.Ordinal));
        Assert.Contains($"limits its category to {ScoringLimits.CategoryWithCritical.ToString(Culture)} points", guide, StringComparison.Ordinal);
        Assert.Contains($"limits the grade to {ScoringLimits.GradeWithCritical}", guide, StringComparison.Ordinal);
        Assert.Contains($"the coverage is below {(ScoringLimits.SmallestCoverage * 100).ToString(Culture)} %", guide, StringComparison.Ordinal);
        Assert.Contains($"{QualityComparer.SmallestDistance.ToString(Culture)} standard errors", guide, StringComparison.Ordinal);
    }

    [Fact]
    public void The_example_of_a_profile_can_be_imported()
    {
        var json = JsonExample().Match(Guide()).Groups["json"].Value;
        var import = new QualityProfileValidator(BuiltInRules.All).Import(json, []);
        Assert.Empty(import.Problems);
        var profile = Assert.Single(import.Profiles);
        Assert.Equal(25, profile.WeightOf(QualityCategory.Security));
        Assert.Equal(["ERR-003", "SEV-005", "TIME-003"], profile.Rules.Select(r => r.RuleId));
        Assert.NotEqual(QualityProfiles.Fingerprint(QualityProfiles.General), QualityProfiles.Fingerprint(profile));
    }

    private static string Guide() => File.ReadAllText(Path.Combine(Docs, "log-quality.md")).ReplaceLineEndings("\n");

    private static string Catalog()
    {
        var rules = BuiltInRules.All.Select(r => r.Info).ToList();
        var text = new StringBuilder();
        Line("# Rules of the log quality analysis");
        Line();
        Line($"All {rules.Count} rules and {QualityProfiles.BuiltIn.Count} profiles of [Log Quality](log-quality.md). This page is created from the application; a test keeps both equal.");
        Line();
        Line("How to read it:");
        Line();
        Line("- **Tolerated** is the affected share that costs nothing, and **0 points** the share from which on the rule scores nothing. See [how the score is calculated](log-quality.md#how-the-score-is-calculated).");
        Line("- **Weight** is the share of the rule in its category. **At most** is its best score as soon as one record is affected.");
        Line("- **Basis**: a *requirement* is demanded by the named document. *Advice* builds on it. Everything else is a recommendation of Log Detective.");
        Line("  All limits and weights are our own; no document defines them.");
        Line("- *Interprets*: the rule draws a conclusion from texts or names, so it can be wrong. Its confidence is lower.");
        Line("- Every number can be changed in a [profile](log-quality.md#make-your-own).");
        Line();
        foreach (var category in rules.GroupBy(r => r.Category))
        {
            Line($"- [{QualityNames.Of(category.Key)}](#{Anchor(QualityNames.Of(category.Key))}) ({category.Count()} rules)");
        }

        Line("- [Profiles](#profiles)");
        foreach (var category in rules.GroupBy(r => r.Category))
        {
            Line();
            Line($"## {QualityNames.Of(category.Key)}");
            Line();
            Line("| Rule | Finds | Severity | Weight | Tolerated | 0 points |");
            Line("|---|---|---|---:|---:|---:|");
            foreach (var rule in category)
            {
                Line($"| [{rule.Id}](#{Anchor(Heading(rule))}) | {Cell(rule.Title)} | {rule.Severity} | {Number(rule.Weight)} | {Number(rule.Tolerated)} % | {Number(rule.Limit)} % |");
            }

            foreach (var rule in category)
            {
                Line();
                Line($"### {Heading(rule)}");
                Line();
                Line(Text(rule.Description));
                Line();
                Line($"- **Counts:** {rule.Unit}. {Text(rule.Applicability)}");
                Line($"- **Why it matters:** {Text(rule.Impact)}");
                Line($"- **Advice:** {Text(rule.Recommendation)}");
                Line($"- **Basis:** {Basis(rule)}");
                var remarks = new List<string>();
                if (rule.Ceiling < 100)
                {
                    remarks.Add($"scores at most {Number(rule.Ceiling)} once one record is affected");
                }

                if (rule.IsHeuristic)
                {
                    remarks.Add("interprets");
                }

                if (rule.Settings.Count > 0)
                {
                    remarks.Add("own settings: " + string.Join(", ", rule.Settings.Select(s => $"{Text(s.Name).ToLowerInvariant()} ({Setting(s)})")));
                }

                if (rule.Related.Count > 0)
                {
                    remarks.Add("related: " + string.Join(", ", rule.Related));
                }

                if (remarks.Count > 0)
                {
                    Line($"- **Remarks:** {string.Join("; ", remarks)}");
                }
            }
        }

        Line();
        Line("## Profiles");
        Line();
        Line("The weights of the categories. Only their proportions matter.");
        Line();
        Line($"| Profile | {string.Join(" | ", Enum.GetValues<QualityCategory>().Select(QualityNames.Of))} |");
        Line($"|---|{string.Concat(Enum.GetValues<QualityCategory>().Select(_ => "---:|"))}");
        foreach (var profile in QualityProfiles.BuiltIn)
        {
            Line($"| {profile.Name} | {string.Join(" | ", Enum.GetValues<QualityCategory>().Select(c => Number(profile.WeightOf(c))))} |");
        }

        var byId = rules.ToDictionary(r => r.Id);
        foreach (var profile in QualityProfiles.BuiltIn)
        {
            Line();
            Line($"### {profile.Name}");
            Line();
            Line(Text(profile.Description));
            Line();
            Line($"- **Expected fields:** {(profile.ExpectedFields.Count == 0 ? "none" : string.Join(", ", profile.ExpectedFields.Select(f => $"`{f.Name}`")))}");
            Line($"- **Smallest number of records:** {profile.MinimumSample}");
            var off = profile.Rules.Where(r => !r.IsEnabled).Select(r => r.RuleId).ToList();
            if (off.Count > 0)
            {
                Line($"- **Switched off:** {string.Join(", ", off)}");
            }

            foreach (var settings in profile.Rules.Where(r => r.IsEnabled))
            {
                var changes = settings.Values.Select(v => $"{Label(byId[settings.RuleId], v.Key)} {v.Value}{UnitOf(byId[settings.RuleId], v.Key)}").Prepend(settings.Weight is { } w ? $"weight {Number(w)}" : null).OfType<string>();
                Line($"- **{settings.RuleId}**, {Lower(byId[settings.RuleId].Title)}: {string.Join(", ", changes)}");
            }
        }

        return text.ToString();

        void Line(string line = "") => text.Append(line).Append('\n');
    }

    private static string Heading(QualityRuleInfo rule) => $"{rule.Id} {Text(rule.Title)}";

    /// <summary>The way in which GitHub makes the anchor of a heading.</summary>
    private static string Anchor(string heading) => NotInAnchor().Replace(heading.ToLowerInvariant(), string.Empty).Replace(' ', '-');

    private static string Basis(QualityRuleInfo rule) => rule.Reference is { } r ? $"{(r.IsRequirement ? "requirement" : "advice")}, [{r.Name}]({r.Url})" : "recommendation of Log Detective";

    private static string Label(QualityRuleInfo rule, string key) => key switch
    {
        QualityRuleInfo.ToleratedKey => "tolerated",
        QualityRuleInfo.LimitKey => "0 points from",
        _ => Lower(Text(rule.Settings.Single(s => s.Key == key).Name)),
    };

    private static string UnitOf(QualityRuleInfo rule, string key) => rule.AllSettings.Single(s => s.Key == key).Unit is { Length: > 0 } unit ? " " + unit : string.Empty;

    private static string Setting(Application.Detection.DetectorSetting setting) => setting.Default.Length > 40 ? "a list" : $"{Text(setting.Default)}{(setting.Unit is { Length: > 0 } unit ? " " + unit : "")}";

    private static string Lower(string text) => text.Length > 1 && char.IsUpper(text[1]) ? text : char.ToLowerInvariant(text[0]) + text[1..];

    private static string Number(double value) => value.ToString("0.##", Culture);

    private static string Cell(string text) => Text(text).Replace("|", "\\|", StringComparison.Ordinal);

    /// <summary>Texts of the application are plain. Markdown must not read anything into them.</summary>
    private static string Text(string text) => MarkdownSign().Replace(text.ReplaceLineEndings(" "), @"\$0");

    [GeneratedRegex(@"[\\*_<>\[\]`]")]
    private static partial Regex MarkdownSign();

    [GeneratedRegex(@"[^\w\- ]")]
    private static partial Regex NotInAnchor();

    [GeneratedRegex(@"^```json\n(?<json>.*?)^```", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex JsonExample();
}
