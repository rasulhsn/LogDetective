using System.Globalization;
using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Scoring;

namespace LogDetective.Desktop.ViewModels.Quality;

/// <summary>Numbers and states of a quality result as they are shown on every page of the section.</summary>
public static class QualityFormat
{
    /// <summary>A small share is not shown as 0 %, and an almost complete one not as 100 %.</summary>
    public static string Percent(double share) => share switch
    {
        <= 0 => "0 %",
        < 0.001 => "< 0.1 %",
        >= 1 => "100 %",
        > 0.999 => "> 99.9 %",
        _ => (share * 100).ToString(share < 0.1 ? "0.0" : "0.#", CultureInfo.CurrentCulture) + " %",
    };

    public static string Points(double points) => points.ToString(points is > 0 and < 10 ? "0.0" : "0", CultureInfo.CurrentCulture);

    public static string Score(double? score) => score is { } value ? Math.Round(value).ToString("0", CultureInfo.CurrentCulture) : "—";

    public static string Change(double value) => Math.Abs(value) < 0.05 ? "±0" : value.ToString("+0.0;−0.0", CultureInfo.CurrentCulture);

    /// <summary>An estimate must be recognised as one wherever it is shown.</summary>
    public static string Count(long value, bool isEstimated) => (isEstimated ? "≈ " : string.Empty) + value.ToString("N0", CultureInfo.CurrentCulture);

    public static string Time(DateTimeOffset? time) => time?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture) ?? "—";

    public static string Period(DateTimeOffset? from, DateTimeOffset? to) => (from, to) switch
    {
        ({ } a, { } b) => $"{Time(a)} to {Time(b)}",
        ({ } a, null) => $"from {Time(a)}",
        (null, { } b) => $"until {Time(b)}",
        _ => "all times",
    };

    public static StatusKind KindOf(QualitySeverity severity) => severity switch
    {
        QualitySeverity.Critical or QualitySeverity.High => StatusKind.Error,
        QualitySeverity.Medium => StatusKind.Warning,
        _ => StatusKind.Neutral,
    };

    /// <summary>The colour never stands alone: the grade or the number is always written next to it.</summary>
    public static StatusKind KindOf(double? score) => score is not { } value ? StatusKind.Neutral : QualityScorer.GradeOf(value) switch
    {
        QualityGrade.A or QualityGrade.B => StatusKind.Success,
        QualityGrade.C => StatusKind.Warning,
        _ => StatusKind.Error,
    };

    public static StatusKind KindOf(RuleOutcome outcome) => outcome.Status switch
    {
        RuleStatus.Finding => KindOf(outcome.Severity),
        RuleStatus.Passed => StatusKind.Success,
        RuleStatus.Unavailable or RuleStatus.Failed => StatusKind.Warning,
        _ => StatusKind.Neutral,
    };
}
