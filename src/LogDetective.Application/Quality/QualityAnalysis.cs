using System.Text.Json.Serialization;
using LogDetective.Application.Quality.Records;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality;

public enum RuleStatus
{
    /// <summary>Checked, with a finding.</summary>
    Finding = 0,

    /// <summary>Checked; nothing, or not more than the profile tolerates, is affected.</summary>
    Passed,

    /// <summary>The logs contain nothing that the rule is about.</summary>
    NotApplicable,

    /// <summary>The rule is about these logs, but something that it needs is missing.</summary>
    Unavailable,

    Disabled,

    /// <summary>The rule itself failed.</summary>
    Failed,

    /// <summary>Measured but not judged yet.</summary>
    Evaluated,
}

/// <summary>How far the records support a result.</summary>
public enum QualityConfidence
{
    Low = 0,
    Medium,
    High,
}

public sealed record NoteCount(string Note, long Count);

/// <summary>The result of one rule. Holds everything that is shown, so a stored result does not depend on later rules.</summary>
public sealed record RuleOutcome
{
    public required string RuleId { get; init; }

    public int RuleVersion { get; init; } = 1;

    public required string Title { get; init; }

    public QualityCategory Category { get; init; }

    public QualitySeverity Severity { get; init; }

    public RuleStatus Status { get; init; }

    /// <summary>Why there is no result.</summary>
    public string? Reason { get; init; }

    public string Unit { get; init; } = "records";

    public long Applicable { get; init; }

    public long Affected { get; init; }

    public double Share => Applicable == 0 ? 0 : (double)Affected / Applicable;

    public bool IsEstimated { get; init; }

    public bool IsHeuristic { get; init; }

    public QualityConfidence Confidence { get; init; }

    /// <summary>0 to 100. Null when the rule does not count.</summary>
    public double? Score { get; init; }

    /// <summary>Why a checked rule does not count.</summary>
    public string? NotScoredReason { get; init; }

    public double Weight { get; init; }

    /// <summary>Points of the overall score that depend on this rule.</summary>
    public double Points { get; init; }

    /// <summary>Points that the finding costs. Over all rules they add up to 100 minus the score.</summary>
    public double PointsLost { get; init; }

    public string? Observation { get; init; }

    public IReadOnlyList<NoteCount> Notes { get; init; } = [];

    public IReadOnlyList<AffectedCount> Services { get; init; } = [];

    /// <summary>By the id of the source.</summary>
    public IReadOnlyList<AffectedCount> Sources { get; init; } = [];

    public IReadOnlyList<QualityEvidence> Evidence { get; init; } = [];

    public bool IsFinding => Status == RuleStatus.Finding;

    public bool IsCritical => IsFinding && Severity == QualitySeverity.Critical;
}

public enum QualityMode
{
    /// <summary>The first records of every source.</summary>
    Quick = 0,

    /// <summary>Every record.</summary>
    Full,

    /// <summary>A share of all operations, chosen by a hash of their identifier.</summary>
    Sample,

    /// <summary>Records of a live tail as they arrive.</summary>
    Continuous,
}

/// <summary>What was analyzed. Two results can only be compared fairly when this is alike.</summary>
public sealed record AnalyzedScope
{
    public required string Description { get; init; }

    public IReadOnlyList<string> Sources { get; init; } = [];

    public string? Service { get; init; }

    public string? Version { get; init; }

    public DateTimeOffset? From { get; init; }

    public DateTimeOffset? To { get; init; }

    public QualityMode Mode { get; init; }

    /// <summary>Share of the records that a sample contains, from 0 to 1.</summary>
    public double SampleShare { get; init; } = 1;

    /// <summary>Records that were read, whether they were analyzed or not.</summary>
    public long RecordsRead { get; init; }
}

public sealed record VolumeCount(string Name, long Records, long Bytes);

public sealed record TemplateVolume(string Text, long Records, long Bytes, double Share, LogSeverity Level, bool IsNamed, bool HasValues, IReadOnlyList<string> Services, long BusiestMinute);

public sealed record VolumeReport
{
    public long Records { get; init; }

    public long Bytes { get; init; }

    public double Average { get; init; }

    public long Median { get; init; }

    public long P95 { get; init; }

    public long P99 { get; init; }

    public long Largest { get; init; }

    /// <summary>Some sources do not deliver the original text, so sizes are derived from the fields.</summary>
    public bool IsEstimated { get; init; }

    public long Duplicates { get; init; }

    /// <summary>Records that could be compared with earlier ones.</summary>
    public long Comparable { get; init; }

    public DateTimeOffset? First { get; init; }

    public DateTimeOffset? Last { get; init; }

    public IReadOnlyList<VolumeCount> Services { get; init; } = [];

    public IReadOnlyList<VolumeCount> Levels { get; init; } = [];

    public IReadOnlyList<VolumeCount> Sources { get; init; } = [];

    /// <summary>The templates with the most records.</summary>
    public IReadOnlyList<TemplateVolume> Templates { get; init; } = [];

    public int TemplateCount { get; init; }
}

public sealed record TypeCount(FieldKind Kind, long Records);

public sealed record FieldInService(string Service, double Presence, FieldKind Type);

/// <summary>One field of the discovered schema.</summary>
public sealed record SchemaField
{
    public required string Path { get; init; }

    /// <summary>What the field means, when its name is known.</summary>
    public FieldRole Role { get; init; }

    public IReadOnlyList<TypeCount> Types { get; init; } = [];

    /// <summary>Records with the field, and that number as a share of the records with fields.</summary>
    public long Records { get; init; }

    public double Presence { get; init; }

    public double NullShare { get; init; }

    public double EmptyShare { get; init; }

    public long Distinct { get; init; }

    public bool IsDistinctEstimated { get; init; }

    /// <summary>Masked.</summary>
    public IReadOnlyList<string> Examples { get; init; } = [];

    public DateTimeOffset? First { get; init; }

    public DateTimeOffset? Last { get; init; }

    public IReadOnlyList<FieldInService> Services { get; init; } = [];

    public bool IsNested { get; init; }

    /// <summary>The field has values of more than one type.</summary>
    public bool HasConflict => Types.Count > 1;

    /// <summary>The field of the profile that this one fulfils.</summary>
    public bool IsExpected { get; init; }
}

/// <summary>How many records have a value for a piece of information.</summary>
/// <param name="Applicable">Records that should have it, see <paramref name="Basis"/>.</param>
public sealed record FieldCoverage(string Name, long Present, long Applicable, string Basis)
{
    public double Share => Applicable == 0 ? 0 : (double)Present / Applicable;
}

public sealed record SpellingCount(LogSeverity Level, string Text, long Records);

public sealed record TimeReport
{
    public long Records { get; init; }

    /// <summary>Records with a time that could be read.</summary>
    public long Dated { get; init; }

    /// <summary>Records whose text shows how the time is written.</summary>
    public long WithText { get; init; }

    public long WithZone { get; init; }

    public long WithoutZone { get; init; }

    public long Ambiguous { get; init; }

    public IReadOnlyList<NoteCount> Formats { get; init; } = [];

    /// <summary>Services by the finest unit of their times.</summary>
    public IReadOnlyList<NoteCount> Precisions { get; init; } = [];
}

/// <summary>The complete result of an analysis. It contains no original value of a field that is known to be confidential.</summary>
public sealed record QualityAnalysis
{
    /// <summary>Raised when the calculation changes.</summary>
    public const string CurrentAnalyzerVersion = "1.0";

    public string AnalyzerVersion { get; init; } = CurrentAnalyzerVersion;

    public required string ProfileId { get; init; }

    public required string ProfileName { get; init; }

    /// <summary>Equal for profiles that judge alike, whatever their name is.</summary>
    public required string ProfileFingerprint { get; init; }

    public required AnalyzedScope Scope { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public TimeSpan Duration { get; init; }

    /// <summary>Records that were analyzed.</summary>
    public long Records { get; init; }

    /// <summary>Records in a format that Log Detective was not told about. This is no defect of the logs.</summary>
    public long Foreign { get; init; }

    /// <summary>False while the analysis runs, after it was cancelled and when a source could not be read to its end.</summary>
    public bool IsComplete { get; init; }

    /// <summary>What limits the conclusions: damaged files, limits of this application, samples.</summary>
    public IReadOnlyList<string> Limitations { get; init; } = [];

    public required QualityScore Score { get; init; }

    public IReadOnlyList<RuleOutcome> Rules { get; init; } = [];

    public IReadOnlyList<ServiceScore> Services { get; init; } = [];

    public VolumeReport Volume { get; init; } = new();

    public TimeReport Times { get; init; } = new();

    public IReadOnlyList<SpellingCount> Spellings { get; init; } = [];

    public IReadOnlyList<FieldCoverage> Identifiers { get; init; } = [];

    public IReadOnlyList<FieldCoverage> Context { get; init; } = [];

    public IReadOnlyList<SchemaField> Fields { get; init; } = [];

    /// <summary>Libraries whose usual field names were found. The code of the application is not known.</summary>
    public IReadOnlyList<string> Frameworks { get; init; } = [];

    [JsonIgnore]
    public IEnumerable<RuleOutcome> Findings => Rules.Where(r => r.IsFinding);
}
