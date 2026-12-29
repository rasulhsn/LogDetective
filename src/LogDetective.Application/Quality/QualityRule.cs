using LogDetective.Application.Detection;
using LogDetective.Application.Quality.Records;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality;

/// <summary>What a rule looks at.</summary>
public enum QualityRuleLevel
{
    /// <summary>Each record on its own.</summary>
    Record = 0,

    /// <summary>Many records together.</summary>
    Aggregate,

    /// <summary>The records of one operation.</summary>
    Transaction,

    /// <summary>A service or a source as a whole.</summary>
    Source,

    /// <summary>Several services or sources compared with each other.</summary>
    CrossSource,
}

/// <summary>How much time a rule needs per record, compared with reading the record.</summary>
public enum QualityRuleCost
{
    Low = 0,
    Medium,
    High,
}

public enum QualitySeverity
{
    /// <summary>Worth a look. Whether it is a problem depends on facts that logs do not contain.</summary>
    Suggestion = 0,
    Low,
    Medium,
    High,
    Critical,
}

/// <summary>Everything that is known about a rule before it runs. The identifier never changes and is never used again.</summary>
public sealed record QualityRuleInfo
{
    public const string ToleratedKey = "tolerated";
    public const string LimitKey = "limit";

    public required string Id { get; init; }

    /// <summary>Raised when the rule judges the same records differently. Results of different versions are not comparable.</summary>
    public int Version { get; init; } = 1;

    public required string Title { get; init; }

    /// <summary>What the rule detects.</summary>
    public required string Description { get; init; }

    public required QualityCategory Category { get; init; }

    public required QualitySeverity Severity { get; init; }

    public QualityRuleLevel Level { get; init; }

    public QualityRuleCost Cost { get; init; }

    /// <summary>Which records, fields or operations the rule is about. Others do not count.</summary>
    public required string Applicability { get; init; }

    /// <summary>What is counted, in the plural.</summary>
    public string Unit { get; init; } = "records";

    public IReadOnlyList<FieldRole> RequiredFields { get; init; } = [];

    /// <summary>Why it matters in an investigation.</summary>
    public required string Impact { get; init; }

    public required string Recommendation { get; init; }

    /// <summary>What the rule measures after the logs were improved.</summary>
    public required string Verification { get; init; }

    /// <summary>A public document that the rule follows. Rules without one are recommendations of this application.</summary>
    public QualityReference? Reference { get; init; }

    /// <summary>Topic of the code examples.</summary>
    public QualityTopic? Topic { get; init; }

    /// <summary>Why the rule could not check anything although records of its kind exist.</summary>
    public string UnavailableReason { get; init; } = "The records do not contain what the rule needs.";

    /// <summary>The rule interprets the records instead of reading a fact from them.</summary>
    public bool IsHeuristic { get; init; }

    private readonly double? _weight;

    /// <summary>Share of the rule in the score of its category. A suggestion counts half when the rule does not say anything else.</summary>
    public double Weight { get => _weight ?? (Severity == QualitySeverity.Suggestion ? 0.5 : 1); init => _weight = value; }

    /// <summary>Affected share in percent that costs no points.</summary>
    public double Tolerated { get; init; }

    /// <summary>Affected share in percent from which on the rule scores 0.</summary>
    public double Limit { get; init; } = 100;

    /// <summary>The best score of the rule once a single record is affected.</summary>
    public double Ceiling { get; init; } = 100;

    /// <summary>Settings besides the two shares that every rule has.</summary>
    public IReadOnlyList<DetectorSetting> Settings { get; init; } = [];

    /// <summary>Rules about the same defect. Each defect is scored by one rule only; the others refer to it.</summary>
    public IReadOnlyList<string> Related { get; init; } = [];

    /// <summary>Every setting that a profile can change.</summary>
    public IReadOnlyList<DetectorSetting> AllSettings =>
    [
        .. Settings,
        new(ToleratedKey, "Tolerated share", DetectorSettingKind.Number, Text(Tolerated), "Share of affected " + Unit + " that costs no points") { Maximum = 100, Unit = "%" },
        new(LimitKey, "Share for 0 points", DetectorSettingKind.Number, Text(Limit), "Share of affected " + Unit + " from which on the rule scores 0") { Maximum = 100, Unit = "%" },
    ];

    private static string Text(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <param name="IsRequirement">The document demands it. Otherwise the rule only builds on its advice.</param>
public sealed record QualityReference(string Name, string Url, bool IsRequirement = false)
{
    public static readonly QualityReference OpenTelemetryLogs = new("OpenTelemetry Logs Data Model", "https://opentelemetry.io/docs/specs/otel/logs/data-model/");
    public static readonly QualityReference OpenTelemetryConventions = new("OpenTelemetry Semantic Conventions", "https://opentelemetry.io/docs/specs/semconv/");
    public static readonly QualityReference TraceContext = new("W3C Trace Context", "https://www.w3.org/TR/trace-context/");
    public static readonly QualityReference OwaspLogging = new("OWASP Logging Cheat Sheet", "https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html");
    public static readonly QualityReference Rfc3339 = new("RFC 3339, Date and Time on the Internet", "https://www.rfc-editor.org/rfc/rfc3339");
    public static readonly QualityReference Rfc8259 = new("RFC 8259, The JSON Data Interchange Format", "https://www.rfc-editor.org/rfc/rfc8259");
}

/// <summary>What a rule says about one record.</summary>
public readonly record struct RuleVerdict
{
    private enum Kind
    {
        NotApplicable = 0,
        Good,
        Bad,
        Unknown,
    }

    private readonly Kind _kind;

    private RuleVerdict(Kind kind, string? note) => (_kind, Note) = (kind, note);

    /// <summary>The rule is not about this record.</summary>
    public static RuleVerdict NotApplicable => default;

    public static RuleVerdict Good { get; } = new(Kind.Good, null);

    /// <summary>The rule is about this record, but the record does not contain what is needed to judge it.</summary>
    public static RuleVerdict Unknown { get; } = new(Kind.Unknown, null);

    /// <param name="note">What was found. Records with the same note are counted together, so it must not contain values of the record.</param>
    public static RuleVerdict Bad(string? note = null) => new(Kind.Bad, note);

    public static RuleVerdict Of(bool isGood, string? note = null) => isGood ? Good : Bad(note);

    public string? Note { get; }

    public bool IsApplicable => _kind is Kind.Good or Kind.Bad;

    public bool IsAffected => _kind == Kind.Bad;

    public bool IsUnknown => _kind == Kind.Unknown;
}

/// <summary>
/// One check of the quality of logs. A rule is deterministic, does not know the others and says in <see cref="Start"/> what
/// it needs, so that all rules can share one pass over the records. New rules are registered in the service container or
/// by a plugin; the analysis itself does not have to be changed for them.
/// </summary>
public interface ILogQualityRule
{
    QualityRuleInfo Info { get; }

    /// <summary>Called once per analysis, before the first record.</summary>
    void Start(QualityRuleContext context);
}

/// <summary>A rule that is described by its data and one function.</summary>
public sealed class QualityRule(QualityRuleInfo info, Action<QualityRuleContext> start) : ILogQualityRule
{
    public QualityRuleInfo Info => info;

    public void Start(QualityRuleContext context) => start(context);

    /// <summary>A rule that judges each record on its own, without settings.</summary>
    public static QualityRule ForRecords(QualityRuleInfo info, Func<QualityRecord, RuleVerdict> judge) => new(info, c => c.Judge(judge));

    /// <summary>A rule that compares what a collector has gathered.</summary>
    public static QualityRule ForAll<T>(QualityRuleInfo info, Func<QualityRuleContext, T, RuleResult> evaluate)
        where T : class, IRecordCollector, new() =>
        new(info, c =>
        {
            var collector = c.Share(() => new T());
            c.Finish(_ => evaluate(c, collector));
        });
}

/// <summary>
/// Gathers something about all records that several rules can use. Records arrive one after the other in the order of their
/// source. The memory must have a limit, because the number of records has none.
/// </summary>
public interface IRecordCollector
{
    void Observe(QualityRecord record);
}
