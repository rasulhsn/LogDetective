using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality.Scoring;

public enum QualityGrade
{
    /// <summary>Too little could be checked for a reliable number.</summary>
    InsufficientData = 0,
    F,
    D,
    C,
    B,
    A,
}

/// <param name="Score">Null when no rule of the category counts.</param>
/// <param name="Points">Points of the overall score that the category decides.</param>
public sealed record CategoryScore(QualityCategory Category, double? Score, double Weight, double Points, double PointsLost, int Scored, int Findings, int Unavailable, bool IsLimited);

/// <summary>A score with everything that is needed to judge how much it says.</summary>
public sealed record QualityScore
{
    /// <summary>0 to 100. Null when the data is not sufficient.</summary>
    public double? Value { get; init; }

    public QualityGrade Grade { get; init; }

    /// <summary>Why there is no score, or why the grade is lower than the number suggests.</summary>
    public string? Remark { get; init; }

    /// <summary>Share of the checks that apply to these logs and could be carried out, by weight. Independent of the quality.</summary>
    public double Coverage { get; init; }

    public QualityConfidence Confidence { get; init; }

    public int Critical { get; init; }

    public int Findings { get; init; }

    public int Unavailable { get; init; }

    public int NotApplicable { get; init; }

    public int Scored { get; init; }

    public IReadOnlyList<CategoryScore> Categories { get; init; } = [];
}

/// <param name="Foreign">Records whose format was not understood.</param>
public sealed record ServiceScore(string Service, long Records, bool IsNamed, QualityScore Score, long Foreign = 0);
