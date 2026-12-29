using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality;

/// <summary>Names for people, the same on the pages and in reports.</summary>
public static class QualityNames
{
    public static string Of(QualityCategory category) => category switch
    {
        QualityCategory.Time => "Timestamps",
        QualityCategory.Structure => "Structure and schema",
        QualityCategory.Correlation => "Correlation",
        QualityCategory.Errors => "Errors and exceptions",
        QualityCategory.Severity => "Levels",
        QualityCategory.Security => "Security and privacy",
        QualityCategory.Noise => "Volume and noise",
        QualityCategory.Context => "Messages and context",
        _ => "Investigation readiness",
    };

    public static string Of(QualityMode mode) => mode switch
    {
        QualityMode.Quick => "Quick scan",
        QualityMode.Full => "Full analysis",
        QualityMode.Sample => "Sample",
        _ => "Continuous analysis",
    };

    public static string Of(RuleStatus status) => status switch
    {
        RuleStatus.Finding => "Finding",
        RuleStatus.Passed => "Passed",
        RuleStatus.NotApplicable => "Does not apply",
        RuleStatus.Unavailable => "Could not be checked",
        RuleStatus.Disabled => "Switched off",
        RuleStatus.Failed => "Rule failed",
        _ => "Not judged",
    };

    public static string Of(Scoring.QualityGrade grade) => grade == Scoring.QualityGrade.InsufficientData ? "Insufficient data" : grade.ToString();
}
