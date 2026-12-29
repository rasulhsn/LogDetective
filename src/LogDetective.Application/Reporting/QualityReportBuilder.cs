using System.Globalization;
using LogDetective.Application.Common;
using LogDetective.Application.Masking;
using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Domain.Quality;
using static LogDetective.Application.Reporting.ReportColors;

namespace LogDetective.Application.Reporting;

/// <summary>What the user chose for a report about the quality of logs.</summary>
public sealed record QualityReportContent
{
    public required string Title { get; init; }

    public required string WorkspaceName { get; init; }

    /// <summary>Conclusions in the user's own words.</summary>
    public string? Summary { get; init; }

    public required QualityAnalysis Analysis { get; init; }

    /// <summary>Descriptions of the rules by id. A rule of an old result may no longer exist.</summary>
    public required IReadOnlyDictionary<string, QualityRuleInfo> Rules { get; init; }

    /// <summary>Masked records per finding; 0 leaves them out.</summary>
    public int MaxEvidence { get; init; } = 3;

    public bool IncludeExamples { get; init; } = true;

    public CostEstimate? Cost { get; init; }

    public QualityComparison? Comparison { get; init; }

    public Func<string, string> SourceName { get; init; } = id => id;
}

/// <summary>Arranges the result of a log quality analysis for the report writers.</summary>
public static class QualityReportBuilder
{
    public const string Heuristic = "The score is an assessment by the rules of Log Detective. It is not a certificate, no proof of compliance with a law or a standard, and not a judgement about the application itself.";

    private const int MaxServices = 30;
    private const int MaxTemplates = 20;
    private const int MaxImprovements = 10;

    public static Report Build(QualityReportContent content, SensitiveDataMasker masker, DateTimeOffset now)
    {
        var analysis = content.Analysis;
        var blocks = new List<ReportBlock>
        {
            new TextBlock($"Workspace: {content.WorkspaceName}. Created {ReportBuilder.Time(now)}. Times are local (UTC{now.ToLocalTime():zzz}).", TextStyle.Muted),
        };
        if (!string.IsNullOrWhiteSpace(content.Summary))
        {
            blocks.Add(new HeadingBlock("Summary"));
            blocks.Add(new TextBlock(content.Summary.Trim()));
        }

        AddAssessment(blocks, analysis);
        AddScope(blocks, analysis);
        AddCategories(blocks, analysis);
        AddImprovements(blocks, content);
        AddFindings(blocks, content);
        AddServices(blocks, analysis);
        AddVolume(blocks, content);
        AddComparison(blocks, content.Comparison);
        AddUnchecked(blocks, analysis);
        AddMethod(blocks, analysis);

        // Texts of records were masked by the analysis. Names, notes and the summary pass through the same masking here.
        return ReportBuilder.Masked(content.Title, blocks, masker.AlwaysOn(), now);
    }

    /// <summary>The result in short, for a report that is mainly about something else.</summary>
    public static IReadOnlyList<ReportTable> Tables(QualityAnalysis analysis, int maxRows)
    {
        var score = analysis.Score;
        var result = score.Value is { } value ? $"{Number(value)} of 100 points, grade {QualityNames.Of(score.Grade)}" : "No score, because the data is not sufficient";
        var note = $"{result}. {analysis.Scope.Description}, {Count(analysis.Records)} records, profile {analysis.ProfileName}, coverage {Percent(score.Coverage)}." +
                   (analysis.IsComplete ? string.Empty : " The analysis is not complete.") + $" {Heuristic}";
        var tables = new List<ReportTable>
        {
            new("Log quality", ["Category", "Points", "Findings"],
                score.Categories.Select(c => (IReadOnlyList<string>)[QualityNames.Of(c.Category), c.Score is { } s ? Number(s) : "—", Count(c.Findings)]).ToList(), score.Categories.Count, note),
        };
        var findings = Ordered(analysis.Findings).ToList();
        if (findings.Count > 0)
        {
            tables.Add(new ReportTable("Log quality findings", ["Severity", "Rule", "Finding", "Affected", "Share"],
                findings.Take(maxRows).Select(f => (IReadOnlyList<string>)[f.Severity.ToString(), f.RuleId, f.Title, $"{Count(f.Affected)} {f.Unit}", Percent(f.Share)]).ToList(), findings.Count));
        }

        return tables;
    }

    private static IEnumerable<RuleOutcome> Ordered(IEnumerable<RuleOutcome> findings) =>
        findings.OrderByDescending(f => f.Severity).ThenByDescending(f => f.PointsLost).ThenBy(f => f.RuleId, StringComparer.Ordinal);

    private static void AddAssessment(List<ReportBlock> blocks, QualityAnalysis analysis)
    {
        var score = analysis.Score;
        blocks.Add(new HeadingBlock("Overall assessment"));
        blocks.Add(new TextBlock(score.Value is { } value ? $"{Number(value)} of 100 points, grade {QualityNames.Of(score.Grade)}" : "No score: the data is not sufficient", TextStyle.Strong));
        if (score.Remark is { } remark)
        {
            blocks.Add(new TextBlock(remark, TextStyle.Warning));
        }

        blocks.Add(new TableBlock([new("Measure", 1.4), new("Value"), new("Meaning", 3)],
        [
            ["Coverage", Percent(score.Coverage), "Share of the checks that apply to these logs and could be carried out. It says nothing about the quality."],
            ["Confidence", score.Confidence.ToString(), "How far the records support the score: number of records, estimates, and rules that interpret texts."],
            ["Critical findings", Count(score.Critical), "They limit the category to 50 points and the grade to C."],
            ["Findings", Count(score.Findings), "Rules that found more than the profile tolerates."],
            ["Checks without a result", Count(score.Unavailable), "They apply, but the records lack what they need."],
        ]));
        blocks.Add(new TextBlock(Heuristic, TextStyle.Muted));
    }

    private static void AddScope(List<ReportBlock> blocks, QualityAnalysis analysis)
    {
        var scope = analysis.Scope;
        var rows = new List<IReadOnlyList<string>>
        {
            new[] { "Scope", scope.Description },
            new[] { "Sources", scope.Sources.Count == 0 ? "—" : string.Join(", ", scope.Sources) },
            new[] { "Way of reading", QualityNames.Of(scope.Mode) + (scope.Mode is QualityMode.Sample ? $", about {Percent(scope.SampleShare)} of the operations" : string.Empty) },
            new[] { "Records", scope.RecordsRead == analysis.Records ? Count(analysis.Records) : $"{Count(analysis.Records)} analyzed of {Count(scope.RecordsRead)} read" },
            new[] { "Period of the records", analysis.Volume.First is { } first ? $"{ReportBuilder.Time(first)} to {ReportBuilder.Time(analysis.Volume.Last)}" : "No record has a time" },
            new[] { "Profile", $"{analysis.ProfileName} (version {analysis.ProfileFingerprint})" },
            new[] { "Analyzed", $"{ReportBuilder.Time(analysis.StartedAt)}, version {analysis.AnalyzerVersion} of the analysis" },
        };
        if (scope.Service is { } service)
        {
            rows.Insert(1, ["Service", service]);
        }

        if (scope.Version is { } version)
        {
            rows.Insert(1, ["Application version", version]);
        }

        blocks.Add(new HeadingBlock("Scope and limits"));
        blocks.Add(new TableBlock([new("Property"), new("Value", 4)], rows));
        if (!analysis.IsComplete)
        {
            blocks.Add(new TextBlock("The analysis is not complete. Records are missing, so findings can be missing too.", TextStyle.Warning));
        }

        blocks.AddRange(analysis.Limitations.Distinct().Select(l => new TextBlock(l, TextStyle.Warning)));
    }

    private static void AddCategories(List<ReportBlock> blocks, QualityAnalysis analysis)
    {
        blocks.Add(new HeadingBlock("Score by category"));
        blocks.Add(new FigureBlock(CategoryBars(analysis.Score.Categories), "Points of each category from 0 to 100. A category without a bar had no check that counts."));
        blocks.Add(new TableBlock([new("Category", 2), new("Score"), new("Weight"), new("Points lost"), new("Scored rules"), new("Findings"), new("Without result")],
            analysis.Score.Categories.Select(c => (IReadOnlyList<string>)
            [
                QualityNames.Of(c.Category) + (c.IsLimited ? " (limited by a critical finding)" : string.Empty), c.Score is { } s ? Number(s) : "—", c.Score is null ? "—" : Number(c.Points) + " %",
                Number(c.PointsLost), Count(c.Scored), Count(c.Findings), Count(c.Unavailable),
            ]).ToList()));
    }

    /// <summary>One bar per category. The number stands next to it, so nothing depends on the length or the colour alone.</summary>
    internal static Drawing CategoryBars(IReadOnlyList<CategoryScore> categories)
    {
        const double left = 170;
        const double full = 480;
        const double row = 24;
        var height = (categories.Count * row) + 24;
        var shapes = new List<Shape>();
        for (var i = 0; i <= 4; i++)
        {
            var x = left + (full * i / 4);
            shapes.Add(new LineShape(x, 0, x, height - 18, Line));
            shapes.Add(new LabelShape(x, height - 6, (i * 25).ToString(CultureInfo.InvariantCulture), 9, Muted, Anchor: TextAnchor.Middle));
        }

        for (var i = 0; i < categories.Count; i++)
        {
            var y = i * row;
            shapes.Add(new LabelShape(0, y + 16, QualityNames.Of(categories[i].Category), 11, Text));
            if (categories[i].Score is { } score)
            {
                shapes.Add(new BoxShape(left, y + 5, Math.Max(1, full * score / 100), 13, Accent));
                shapes.Add(new LabelShape(left + (full * score / 100) + 6, y + 16, Number(score), 11, Text, IsBold: true));
            }
            else
            {
                shapes.Add(new LabelShape(left + 6, y + 16, "not scored", 10, Muted));
            }
        }

        return new Drawing(720, height, shapes);
    }

    private static void AddImprovements(List<ReportBlock> blocks, QualityReportContent content)
    {
        var improvements = content.Analysis.Findings.Where(f => f.PointsLost > 0).OrderByDescending(f => f.PointsLost).Take(MaxImprovements).ToList();
        if (improvements.Count == 0)
        {
            return;
        }

        blocks.Add(new HeadingBlock("Improvements with the largest effect"));
        blocks.Add(new TableBlock([new("Points"), new("Rule"), new("Finding", 2), new("What to do", 4)],
            improvements.Select(f => (IReadOnlyList<string>)["+" + Number(f.PointsLost), f.RuleId, f.Title, content.Rules.GetValueOrDefault(f.RuleId)?.Recommendation ?? "—"]).ToList()));
        blocks.Add(new TextBlock("Points that the overall score would gain if the finding disappeared and everything else stayed the same.", TextStyle.Muted));
    }

    private static void AddFindings(List<ReportBlock> blocks, QualityReportContent content)
    {
        blocks.Add(new HeadingBlock("Findings"));
        var findings = Ordered(content.Analysis.Findings).ToList();
        if (findings.Count == 0)
        {
            blocks.Add(new TextBlock("No rule found more than the profile tolerates. This does not prove that the logs have no defects."));
            return;
        }

        foreach (var finding in findings)
        {
            var rule = content.Rules.GetValueOrDefault(finding.RuleId);
            blocks.Add(new HeadingBlock($"{finding.RuleId}: {finding.Title}", 2));
            blocks.Add(new TextBlock($"{finding.Severity} · {QualityNames.Of(finding.Category)} · {Count(finding.Affected)} of {Count(finding.Applicable)} {finding.Unit} ({Percent(finding.Share)})" +
                                     (finding.IsEstimated ? " · estimated" : string.Empty) + $" · confidence {finding.Confidence.ToString().ToLowerInvariant()}" +
                                     (finding.PointsLost > 0 ? $" · costs {Number(finding.PointsLost)} points" : string.Empty), TextStyle.Strong));
            if (finding.Observation is { } observation)
            {
                blocks.Add(new TextBlock(observation));
            }

            if (finding.Notes.Count > 0)
            {
                blocks.Add(new TextBlock("Found: " + string.Join("; ", finding.Notes.Take(8).Select(n => $"{n.Note} ({Count(n.Count)})")) + "."));
            }

            if (finding.Services.Any(s => s.Affected > 0))
            {
                blocks.Add(new TextBlock("Services: " + Affected(finding.Services, n => n) + "."));
            }

            if (finding.Sources.Any(s => s.Affected > 0))
            {
                blocks.Add(new TextBlock("Sources: " + Affected(finding.Sources, content.SourceName) + "."));
            }

            if (rule is not null)
            {
                blocks.Add(new TextBlock("Why it matters: " + rule.Impact));
                blocks.Add(new TextBlock("What to do: " + rule.Recommendation));
                blocks.Add(new TextBlock("How it is checked again: " + rule.Verification + (rule.Reference is { } reference ? $" Reference: {reference.Name}, {reference.Url}." : string.Empty), TextStyle.Muted));
                AddExample(blocks, content, rule);
            }

            // Saved results contain references to records but no texts.
            var evidence = finding.Evidence.Where(e => e.Text.Length > 0).Take(content.MaxEvidence).ToList();
            if (evidence.Count > 0)
            {
                blocks.Add(new TableBlock([new("Time", 1.6), new("Service"), new("Source"), new("Masked record", 5)],
                    evidence.Select(e => (IReadOnlyList<string>)[ReportBuilder.Time(e.Time), e.Service ?? "—", e.Source, e.Text + (e.Note is null ? string.Empty : $"\n({e.Note})")]).ToList()));
            }
        }
    }

    private static void AddExample(List<ReportBlock> blocks, QualityReportContent content, QualityRuleInfo rule)
    {
        if (!content.IncludeExamples || rule.Topic is not { } topic || content.Analysis.Frameworks.Count == 0)
        {
            return;
        }

        // Without a hint about the library, six examples for every finding would hide the finding.
        var example = QualityExamples.For(topic, content.Analysis.Frameworks)[0];
        blocks.Add(new TableBlock([new($"{example.Framework}: instead of"), new("Recommended")], [[example.Before, example.After]]));
        blocks.Add(new TextBlock(QualityExamples.Disclaimer, TextStyle.Muted));
    }

    private static string Affected(IReadOnlyList<AffectedCount> counts, Func<string, string> name)
    {
        var affected = counts.Where(s => s.Affected > 0).OrderByDescending(s => s.Affected).ToList();
        return string.Join(", ", affected.Take(8).Select(s => $"{name(s.Name)} {Count(s.Affected)} of {Count(s.Applicable)} ({Percent(s.Share)})")) + (affected.Count > 8 ? $" and {affected.Count - 8} more" : string.Empty);
    }

    private static void AddServices(List<ReportBlock> blocks, QualityAnalysis analysis)
    {
        if (analysis.Services.Count == 0)
        {
            return;
        }

        var categories = analysis.Score.Categories.Where(c => c.Score is not null).Select(c => c.Category).ToList();
        blocks.Add(new HeadingBlock("Comparison of the services"));
        blocks.Add(new TableBlock([new("Service", 1.8), new("Records", 1.1), new("Score"), new("Grade"), .. categories.Select(c => new ReportColumn(QualityNames.Of(c)))],
            analysis.Services.OrderBy(s => s.Score.Value ?? double.MaxValue).ThenBy(s => s.Service, StringComparer.OrdinalIgnoreCase).Take(MaxServices).Select(s => (IReadOnlyList<string>)
            [
                s.Service, Count(s.Records), s.Score.Value is { } v ? Number(v) : "—", s.Score.Value is null ? "—" : QualityNames.Of(s.Score.Grade),
                .. categories.Select(c => s.Score.Categories.FirstOrDefault(x => x.Category == c)?.Score is { } own ? Number(own) : "—"),
            ]).ToList()));
        blocks.Add(new TextBlock("—: too few records of the service for a number." + (analysis.Services.Count > MaxServices ? $" The {MaxServices} services with the lowest scores of {analysis.Services.Count} are shown." : string.Empty), TextStyle.Muted));
    }

    private static void AddVolume(List<ReportBlock> blocks, QualityReportContent content)
    {
        var volume = content.Analysis.Volume;
        if (volume.Records == 0)
        {
            return;
        }

        blocks.Add(new HeadingBlock("Volume"));
        blocks.Add(new TableBlock([new("Total"), new("Average record"), new("Median"), new("P95"), new("P99"), new("Largest"), new("Exact repetitions")],
        [[
            ByteText.Format(volume.Bytes), ByteText.Format(volume.Average), ByteText.Format(volume.Median), ByteText.Format(volume.P95), ByteText.Format(volume.P99), ByteText.Format(volume.Largest),
            volume.Comparable == 0 ? "—" : Percent((double)volume.Duplicates / volume.Comparable),
        ]]));
        blocks.Add(new TableBlock([new("Message pattern", 5), new("Records"), new("Size"), new("Share")],
            volume.Templates.Take(MaxTemplates).Select(t => (IReadOnlyList<string>)[t.Text, Count(t.Records), ByteText.Format(t.Bytes), Percent(t.Share)]).ToList()));
        if (content.Cost is not { } cost)
        {
            return;
        }

        string Money(double amount) => $"{amount.ToString("N2", CultureInfo.InvariantCulture)} {cost.Currency}";
        blocks.Add(new HeadingBlock("Estimated cost", 2));
        var rows = new List<IReadOnlyList<string>> { new[] { "All records", $"{Number(cost.Total.GigabytesPerMonth)} GB", $"{Number(cost.Total.StoredGigabytes)} GB", Money(cost.Total.PerMonth) } };
        if (cost.Saving is { } saving)
        {
            rows.Add(["Possible saving", $"{Number(saving.GigabytesPerMonth)} GB", $"{Number(saving.StoredGigabytes)} GB", Money(saving.PerMonth)]);
        }

        blocks.Add(new TableBlock([new("Part", 2), new("Taken in per month"), new("Stored"), new("Cost per month")], rows));
        blocks.AddRange(cost.Assumptions.Select(a => new TextBlock("Assumption: " + a, TextStyle.Muted)));
    }

    private static void AddComparison(List<ReportBlock> blocks, QualityComparison? comparison)
    {
        if (comparison is null)
        {
            return;
        }

        blocks.Add(new HeadingBlock("Comparison"));
        blocks.Add(new TextBlock($"First result: {Name(comparison.Before)}. Second result: {Name(comparison.After)}."));
        blocks.AddRange(comparison.Warnings.Select(w => new TextBlock(w, TextStyle.Warning)));
        blocks.Add(new TableBlock([new("Category", 2), new("First"), new("Second"), new("Change")],
        [
            new[] { "Overall", Score(comparison.Before.Score.Value), Score(comparison.After.Score.Value), Signed(comparison.ScoreChange) },
            new[] { "Coverage", Percent(comparison.Before.Score.Coverage), Percent(comparison.After.Score.Coverage), Signed(comparison.CoverageChange * 100) },
            .. comparison.Categories.Where(c => c.Before is not null || c.After is not null).Select(c => (IReadOnlyList<string>)[QualityNames.Of(c.Category), Score(c.Before), Score(c.After), Signed(c.Difference)]),
        ]));
        var changes = comparison.Rules.Where(r => r.Kind is not (RuleChangeKind.Unchanged or RuleChangeKind.NowChecked)).ToList();
        if (changes.Count > 0)
        {
            blocks.Add(new TableBlock([new("Change"), new("Rule"), new("Finding", 3), new("First"), new("Second")],
                changes.Select(c => (IReadOnlyList<string>)[NameOf(c.Kind), c.RuleId, c.Title, Share(c.Before), Share(c.After)]).ToList()));
        }

        static string Name(QualityAnalysis a) => $"{a.Scope.Description}, {Count(a.Records)} records, {ReportBuilder.Time(a.StartedAt)}";
        static string Score(double? value) => value is { } v ? Number(v) : "—";
        static string Share(RuleOutcome? outcome) => outcome?.Status is RuleStatus.Finding or RuleStatus.Passed ? Percent(outcome.Share) : "not checked";
        static string Signed(double? value) => value is { } v ? (v > 0 ? "+" : string.Empty) + Number(v) : "—";
    }

    public static string NameOf(RuleChangeKind kind) => kind switch
    {
        RuleChangeKind.New => "New",
        RuleChangeKind.Worse => "Worse",
        RuleChangeKind.Better => "Better",
        RuleChangeKind.Resolved => "Resolved",
        RuleChangeKind.Unchanged => "Unchanged",
        RuleChangeKind.NowChecked => "Now checked",
        _ => "No longer checked",
    };

    private static void AddUnchecked(List<ReportBlock> blocks, QualityAnalysis analysis)
    {
        var missing = analysis.Rules.Where(r => r.Status is RuleStatus.Unavailable or RuleStatus.Failed).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        blocks.Add(new HeadingBlock("Checks without a result"));
        blocks.Add(new TextBlock("These checks apply to the logs, but could not be carried out. They are no findings and cost no points; they lower the coverage.", TextStyle.Muted));
        blocks.Add(new TableBlock([new("Rule"), new("Check", 3), new("Reason", 4)], missing.Select(r => (IReadOnlyList<string>)[r.RuleId, r.Title, r.Reason ?? "—"]).ToList()));
    }

    private static void AddMethod(List<ReportBlock> blocks, QualityAnalysis analysis)
    {
        blocks.Add(new HeadingBlock("Method"));
        blocks.Add(new TextBlock("A rule has 100 points up to the tolerated share of affected records and 0 points from its limit on; between them the points fall evenly. " +
                                 "A category is the weighted average of its rules, the overall score the weighted average of the categories. Rules that do not apply or could not be checked do not count."));
        blocks.Add(new TableBlock([new("Rule"), new("Check", 4), new("Version"), new("Result", 1.5), new("Affected", 1.2), new("Points", 0.8)],
            analysis.Rules.Where(r => r.Status is RuleStatus.Finding or RuleStatus.Passed).Select(r => (IReadOnlyList<string>)
                [r.RuleId, r.Title, r.RuleVersion.ToString(CultureInfo.InvariantCulture), QualityNames.Of(r.Status), Percent(r.Share), r.Score is { } s ? Number(s) : "not counted"]).ToList()));
        blocks.Add(new TextBlock(string.Create(CultureInfo.InvariantCulture,
            $"{analysis.Rules.Count(r => r.Status == RuleStatus.NotApplicable)} rules do not apply to these logs; {analysis.Rules.Count(r => r.Status == RuleStatus.Disabled)} are switched off in the profile."), TextStyle.Muted));
    }

    private static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Number(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>A small share is never written as 0 %, and almost all is never written as 100 %.</summary>
    internal static string Percent(double share) => share switch
    {
        > 0 and < 0.001 => "< 0.1 %",
        > 0.999 and < 1 => "> 99.9 %",
        _ => (share * 100).ToString("0.#", CultureInfo.InvariantCulture) + " %",
    };
}
