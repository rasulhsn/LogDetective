using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Application.Reporting;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.Controls.Charts;
using LogDetective.Domain.Quality;

namespace LogDetective.Desktop.ViewModels.Quality;

/// <param name="Worst">The category in which the service is weakest.</param>
public sealed record ProblemService(string Name, string Score, string Grade, string Worst, long Records, StatusKind Kind);

/// <summary>The result at a glance. Every number leads to the place that explains it.</summary>
public sealed partial class OverviewViewModel(QualityStore store) : QualitySectionViewModel(store)
{
    private const int MaxImprovements = 6;
    private const int MaxServices = 6;

    public override QualitySection Section => QualitySection.Overview;

    public override string Title => "Overview";

    public override string Icon => Icons.Home;

    public override string Hint => "Score, coverage and what to improve first";

    public string Heuristic => QualityReportBuilder.Heuristic;

    [ObservableProperty] private string score = "—";
    [ObservableProperty] private double scoreValue;
    [ObservableProperty] private bool hasScore;
    [ObservableProperty] private string grade = string.Empty;
    [ObservableProperty] private StatusKind kind;
    [ObservableProperty] private string? remark;
    [ObservableProperty] private string profileName = string.Empty;
    [ObservableProperty] private string coverage = "—";
    [ObservableProperty] private string confidence = "—";
    [ObservableProperty] private string records = "—";
    [ObservableProperty] private string recordsNote = string.Empty;
    [ObservableProperty] private int critical;
    [ObservableProperty] private int findings;
    [ObservableProperty] private int unavailable;
    [ObservableProperty] private string affectedServices = "—";
    [ObservableProperty] private IReadOnlyList<BarItem> categories = [];
    [ObservableProperty] private IReadOnlyList<BarItem> severities = [];
    [ObservableProperty] private IReadOnlyList<QualityRuleRow> improvements = [];
    [ObservableProperty] private IReadOnlyList<ProblemService> problemServices = [];
    [ObservableProperty] private IReadOnlyList<NamedText> scope = [];
    [ObservableProperty] private IReadOnlyList<string> limitations = [];

    protected override void Show(QualityAnalysis analysis)
    {
        var result = analysis.Score;
        HasScore = result.Value is not null;
        ScoreValue = result.Value ?? 0;
        Score = QualityFormat.Score(result.Value);
        Grade = result.Value is null ? QualityNames.Of(QualityGrade.InsufficientData) : "Grade " + QualityNames.Of(result.Grade);
        Kind = result.Value is null ? StatusKind.Neutral : result.Grade switch { QualityGrade.A or QualityGrade.B => StatusKind.Success, QualityGrade.C => StatusKind.Warning, _ => StatusKind.Error };
        Remark = result.Remark;
        ProfileName = analysis.ProfileName;
        Coverage = QualityFormat.Percent(result.Coverage);
        Confidence = result.Confidence.ToString();
        Records = analysis.Records.ToString("N0");
        RecordsNote = Store.IsPreview ? "so far, more records follow"
            : analysis.Scope.Mode switch
            {
                QualityMode.Sample => $"a sample of {analysis.Scope.RecordsRead:N0} records, numbers are estimates",
                QualityMode.Quick => "the first of each source",
                _ when !analysis.IsComplete => "not all records",
                QualityMode.Continuous => "since the start of the live analysis",
                _ => "every record in the scope",
            };
        (Critical, Findings, Unavailable) = (result.Critical, result.Findings, result.Unavailable);
        Categories = QualityBars.Categories(result);
        var found = analysis.Findings.ToList();
        Severities = QualityBars.Severities(found);
        Improvements = found.Where(f => f.PointsLost > 0).OrderByDescending(f => f.PointsLost).ThenByDescending(f => f.Severity).Take(MaxImprovements).Select(f => new QualityRuleRow(f, null)).ToList();
        ShowServices(analysis, found);
        Scope = ScopeOf(analysis);
        Limitations = analysis.Limitations.Distinct().ToList();
    }

    private void ShowServices(QualityAnalysis analysis, List<RuleOutcome> found)
    {
        var affected = found.SelectMany(f => f.Services).Where(s => s.Affected > 0).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        AffectedServices = $"{analysis.Services.Count(s => affected.Contains(s.Service)):N0} of {analysis.Services.Count:N0}";
        ProblemServices = analysis.Services.Where(s => s.Score.Value is not null).OrderBy(s => s.Score.Value).Take(MaxServices).Select(s => new ProblemService(
            s.Service, QualityFormat.Score(s.Score.Value), QualityNames.Of(s.Score.Grade),
            s.Score.Categories.Where(c => c.Score is not null).MinBy(c => c.Score) is { } worst ? $"{QualityNames.Of(worst.Category)} ({QualityFormat.Score(worst.Score)})" : "—",
            s.Records, QualityFormat.KindOf(s.Score.Value))).ToList();
    }

    public static IReadOnlyList<NamedText> ScopeOf(QualityAnalysis analysis)
    {
        var scope = analysis.Scope;
        List<NamedText> rows =
        [
            new("Scope", scope.Description),
            new("Sources", scope.Sources.Count == 0 ? "—" : string.Join(", ", scope.Sources)),
            new("Way of reading", QualityNames.Of(scope.Mode) + (scope.Mode == QualityMode.Sample ? $", about {QualityFormat.Percent(scope.SampleShare)} of the operations" : string.Empty)),
            new("Records", scope.RecordsRead == analysis.Records ? $"{analysis.Records:N0}" : $"{analysis.Records:N0} analyzed of {scope.RecordsRead:N0} read"),
            new("Period", analysis.Volume.First is null ? "No record has a time" : QualityFormat.Period(analysis.Volume.First, analysis.Volume.Last)),
            new("Profile", $"{analysis.ProfileName} (version {analysis.ProfileFingerprint})"),
            new("Analyzed", $"{QualityFormat.Time(analysis.StartedAt)}, took {(analysis.Duration.TotalSeconds < 10 ? $"{analysis.Duration.TotalSeconds:0.0} s" : $"{analysis.Duration:h\\:mm\\:ss}")}"),
        ];
        if (analysis.Frameworks.Count > 0)
        {
            rows.Add(new("Field names of", string.Join(", ", analysis.Frameworks)));
        }

        return rows;
    }

    [RelayCommand] private void OpenCategory(object? key) => Store.Open(QualitySection.Categories, key);

    [RelayCommand] private void OpenSeverity(object? key) => Store.Open(QualitySection.Findings, new FindingFilter(Severity: key as QualitySeverity?));

    [RelayCommand] private void OpenFinding(QualityRuleRow? row) => Store.Open(QualitySection.Findings, new FindingFilter(RuleId: row?.RuleId));

    [RelayCommand] private void OpenService(ProblemService? service) => Store.Open(QualitySection.Services, service?.Name);

    [RelayCommand] private void OpenCritical() => Store.Open(QualitySection.Findings, new FindingFilter(Severity: QualitySeverity.Critical));

    [RelayCommand] private void OpenFindings() => Store.Open(QualitySection.Findings, new FindingFilter());

    [RelayCommand] private void OpenUnavailable() => Store.Open(QualitySection.Findings, RuleStatus.Unavailable);

    [RelayCommand] private void OpenServices() => Store.Open(QualitySection.Services);

    [RelayCommand] private void OpenRecommendations() => Store.Open(QualitySection.Recommendations);
}
