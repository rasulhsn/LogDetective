using LogDetective.Application.Detection;
using LogDetective.Application.Quality.Records;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality;

/// <summary>Connects one rule with the analysis that runs it.</summary>
public sealed class QualityRuleContext
{
    private readonly Func<Type, Func<IRecordCollector>, IRecordCollector> _share;
    private readonly Func<LogEntry, string?, QualityEvidence> _evidence;
    private readonly HashSet<string> _exceptions;

    internal QualityRuleContext(
        QualityRuleInfo info, QualityProfile profile, QualityOptions options, bool isMasked, Func<Type, Func<IRecordCollector>, IRecordCollector> share, Func<LogEntry, string?, QualityEvidence> evidence)
    {
        Info = info;
        Profile = profile;
        Options = options;
        IsMasked = isMasked;
        Values = new DetectorValues(info.AllSettings, profile.SettingsOf(info.Id)?.Values);
        _share = share;
        _evidence = evidence;
        _exceptions = profile.Exceptions.Where(e => e.RuleId.Equals(info.Id, StringComparison.OrdinalIgnoreCase)).Select(e => e.Service).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public QualityRuleInfo Info { get; }

    public QualityProfile Profile { get; }

    public QualityOptions Options { get; }

    /// <summary>Confidential values were replaced before the records arrived here, so they cannot be found.</summary>
    public bool IsMasked { get; }

    /// <summary>Settings of the rule in this profile.</summary>
    public DetectorValues Values { get; }

    internal Func<QualityRecord, RuleVerdict>? Judgement { get; private set; }

    internal Func<QualityRecord, RuleVerdict>? OrderedJudgement { get; private set; }

    internal Func<QualityFacts, RuleResult>? Conclusion { get; private set; }

    /// <summary>
    /// Judges each record on its own. The function is called by several threads at once, so it may depend on nothing but the
    /// record and constant values.
    /// </summary>
    public void Judge(Func<QualityRecord, RuleVerdict> judge) => Judgement = judge;

    /// <summary>
    /// Judges the records one after the other in their original order, for rules that compare a record with earlier ones; it is
    /// slower than <see cref="Judge"/>. The collectors that the rule got from <see cref="Share{T}"/> have seen the record and
    /// none after it. The counts of its <see cref="MessageTemplate"/> can already include later records.
    /// </summary>
    public void JudgeInOrder(Func<QualityRecord, RuleVerdict> judge) => OrderedJudgement = judge;

    /// <summary>
    /// Called when all records were read, and during a continuous analysis again and again. It must not change what was
    /// collected.
    /// </summary>
    public void Finish(Func<QualityFacts, RuleResult> conclude) => Conclusion = conclude;

    /// <summary>The collector of this type for the whole analysis. The first rule that asks creates it.</summary>
    public T Share<T>(Func<T> create)
        where T : class, IRecordCollector => (T)_share(typeof(T), create);

    public RuleTally NewTally() => new(this);

    /// <summary>A masked copy of a record that supports the finding.</summary>
    public QualityEvidence EvidenceOf(LogEntry entry, string? note = null) => _evidence(entry, note);

    /// <summary>The user decided that the rule does not apply to this service.</summary>
    public bool IsException(string? service) => service is not null && _exceptions.Count > 0 && _exceptions.Contains(service);
}

/// <summary>What a rule can use besides its own observations when all records were read.</summary>
public sealed class QualityFacts
{
    private readonly Lazy<OperationFacts> _operations;

    internal QualityFacts(long records, bool isSample, Func<OperationFacts> operations)
    {
        Records = records;
        IsSample = isSample;
        _operations = new Lazy<OperationFacts>(operations);
    }

    public long Records { get; }

    /// <summary>Only a part of the records was examined.</summary>
    public bool IsSample { get; }

    /// <summary>Requests, messages and jobs that were put together from their identifiers.</summary>
    public OperationFacts Operations => _operations.Value;
}
