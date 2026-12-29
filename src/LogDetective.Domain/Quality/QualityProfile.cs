using LogDetective.Domain.Logs;

namespace LogDetective.Domain.Quality;

/// <summary>The parts of a quality score.</summary>
public enum QualityCategory
{
    Time = 0,
    Structure,
    Correlation,
    Errors,
    Severity,
    Security,
    Noise,
    Context,
    Readiness,
}

public enum ExpectedType
{
    Any = 0,
    Text,
    Number,
    Boolean,
    Object,
    List,
}

/// <summary>A field that records should have.</summary>
/// <param name="Name">A normalized name such as <c>trace_id</c>, or the name of a field in the logs.</param>
/// <param name="Service">Only records of this service. Null: every service.</param>
public sealed record ExpectedField(string Name, ExpectedType Type = ExpectedType.Any, string? Service = null);

/// <summary>Changed settings of one rule. What is not listed keeps its default.</summary>
public sealed record QualityRuleSettings
{
    public required string RuleId { get; init; }

    public bool IsEnabled { get; init; } = true;

    /// <summary>Share of the rule in its category. Null: the default of the rule.</summary>
    public double? Weight { get; init; }

    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();
}

/// <summary>A rule that is not applied to one service, with the reason for it.</summary>
public sealed record QualityException(string RuleId, string Service, string? Reason = null);

/// <summary>A pattern that marks values as confidential, or as harmless when it is in the list of allowed values.</summary>
public sealed record SensitivePattern(string Name, string Pattern, bool IsPersonal = false);

/// <summary>
/// Patterns that recognise what a message says about an operation. Messages in another language need their own words.
/// </summary>
public sealed record QualityVocabulary
{
    /// <summary>The application starts or stops. Such records belong to no request.</summary>
    public string Lifecycle { get; init; } =
        @"\b(application (is )?(start|stopp|shut)|now listening|hosting (environment|started|stopp)|content root|start(ing|ed) (up|application|server|service|worker|host)|shutting down|(server|service|application|worker|host) (is )?(start|stopp)(ed|ing)|configuration loaded|migrations? applied|tomcat|spring boot)\b";

    public string Start { get; init; } = @"\b(start(ed|ing)?|begin(ning|s)?|began|receiv(ed|ing)|processing|handling|executing|consum(ed|ing)|accepted|request starting)\b";

    public string Success { get; init; } = @"\b(complet(ed|ion)|finish(ed)?|succe(eded|ssful|ssfully|ss)|processed|done|handled|executed|responded|committed|delivered|shipped|acknowledged|closed|created|request finished)\b";

    public string Failure { get; init; } = @"\b(fail(ed|ure|s)?|error|abort(ed)?|cancell?ed|reject(ed)?|timed out|timeout|gave up|dead.?letter(ed)?|exception|rolled back|declined)\b";

    public string Retry { get; init; } = @"\b(retry(ing)?|retries|re-?attempt(ing)?|attempt #?\d+|trying again|will try again|backing off|redeliver(ed|y)|reconnect(ing)?)\b";

    public string HealthCheck { get; init; } = @"(/health[a-z]*\b|/live(ness|z)?\b|/ready(ness|z)?\b|/ping\b|/metrics\b|\bhealth.?check|\bheartbeat\b|kube-probe|ELB-HealthChecker)";
}

/// <summary>
/// What good logs mean for one kind of system: which rules apply, how much they count and which fields are expected.
/// Contains data only, so an imported profile cannot run code.
/// </summary>
public sealed record QualityProfile
{
    /// <summary>The documented weights. They add up to 100.</summary>
    public static IReadOnlyDictionary<QualityCategory, double> StandardWeights { get; } = new Dictionary<QualityCategory, double>
    {
        [QualityCategory.Time] = 10, [QualityCategory.Structure] = 15, [QualityCategory.Correlation] = 15, [QualityCategory.Errors] = 10,
        [QualityCategory.Severity] = 5, [QualityCategory.Security] = 15, [QualityCategory.Noise] = 10, [QualityCategory.Context] = 10, [QualityCategory.Readiness] = 10,
    };

    public required string Id { get; init; }

    public required string Name { get; init; }

    public string Description { get; init; } = string.Empty;

    /// <summary>The built-in profile that this one was copied from; its defaults can be restored.</summary>
    public string? BasedOn { get; init; }

    /// <summary>Categories that are not listed have their standard weight. A weight of 0 leaves a category out.</summary>
    public IReadOnlyDictionary<QualityCategory, double> Weights { get; init; } = new Dictionary<QualityCategory, double>();

    public IReadOnlyList<QualityRuleSettings> Rules { get; init; } = [];

    public IReadOnlyList<ExpectedField> ExpectedFields { get; init; } = [];

    /// <summary>More names for normalized fields: <c>trace_id</c> → <c>x-trace</c>.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> FieldAliases { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The meaning of level names that are not standard.</summary>
    public IReadOnlyDictionary<string, LogSeverity> SeverityMappings { get; init; } = new Dictionary<string, LogSeverity>();

    public IReadOnlyList<QualityException> Exceptions { get; init; } = [];

    /// <summary>
    /// Every record belongs to an operation, except when an application starts or stops. Otherwise identifiers are only
    /// expected where a record shows that it belongs to a request, a message or a job.
    /// </summary>
    public bool EveryRecordIsOperation { get; init; }

    public QualityVocabulary Vocabulary { get; init; } = new();

    /// <summary>A rule with fewer applicable records does not count in the score.</summary>
    public int MinimumSample { get; init; } = 20;

    /// <summary>More patterns of confidential values.</summary>
    public IReadOnlyList<SensitivePattern> SensitivePatterns { get; init; } = [];

    /// <summary>Patterns of values that look confidential and are not, for example test accounts.</summary>
    public IReadOnlyList<string> AllowedValues { get; init; } = [];

    /// <summary>More field names whose value is confidential.</summary>
    public IReadOnlyList<string> SensitiveFields { get; init; } = [];

    /// <summary>More field names whose value identifies a person.</summary>
    public IReadOnlyList<string> PersonalFields { get; init; } = [];

    /// <summary>Fields that are not searched for confidential values.</summary>
    public IReadOnlyList<string> UncheckedFields { get; init; } = [];

    public double WeightOf(QualityCategory category) => Weights.TryGetValue(category, out var own) ? own : StandardWeights[category];

    public QualityRuleSettings? SettingsOf(string ruleId) => Rules.LastOrDefault(r => r.RuleId.Equals(ruleId, StringComparison.OrdinalIgnoreCase));

    public QualityProfile WithRule(QualityRuleSettings settings) => this with
    {
        Rules = Rules.Where(r => !r.RuleId.Equals(settings.RuleId, StringComparison.OrdinalIgnoreCase)).Append(settings).ToList(),
    };
}

/// <summary>Quality profiles of a workspace.</summary>
public sealed record QualitySettings
{
    /// <summary>Id of a built-in profile or of one in <see cref="Profiles"/>.</summary>
    public string SelectedProfile { get; init; } = "general";

    public IReadOnlyList<QualityProfile> Profiles { get; init; } = [];

    public LoggingCost? Cost { get; init; }

    /// <summary>Masked examples that an analysis keeps for each finding.</summary>
    public int EvidenceLimit { get; init; } = 30;

    public SnapshotRetention Retention { get; init; } = new();
}

/// <summary>How long saved results are kept. Older ones are deleted when a new one is saved.</summary>
/// <param name="MaxCount">The newest results that are kept.</param>
/// <param name="MaxDays">0 keeps them whatever their age is.</param>
public sealed record SnapshotRetention(int MaxCount = 50, int MaxDays = 0);

/// <summary>Prices that the user entered, for an estimate of what the logs cost.</summary>
public sealed record LoggingCost
{
    public string Currency { get; init; } = "USD";

    /// <summary>Price for one gigabyte that is taken in.</summary>
    public double IngestPerGigabyte { get; init; }

    /// <summary>Price for one gigabyte that is stored for a month.</summary>
    public double StoragePerGigabyteMonth { get; init; }

    public double RetentionDays { get; init; } = 30;

    /// <summary>Stored size as a share of the original size: 0.2 means five times smaller.</summary>
    public double StoredShare { get; init; } = 1;
}
