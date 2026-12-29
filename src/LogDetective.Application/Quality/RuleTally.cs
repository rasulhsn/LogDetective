using LogDetective.Application.Quality.Records;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Quality;

/// <summary>A record that supports a finding. The text is masked when it is created, so no secret gets any further.</summary>
/// <param name="RecordId">Leads back to the original record.</param>
public sealed record QualityEvidence(
    string SourceId, string Source, string RecordId, string? OriginalRecordId, DateTimeOffset? Time, string? Service, string? Level, string Text, string? Note);

public sealed record AffectedCount(string Name, long Applicable, long Affected)
{
    public double Share => Applicable == 0 ? 0 : (double)Affected / Applicable;
}

/// <summary>Counts of one rule: how much it is about, how much is affected, where, and some examples.</summary>
public sealed class RuleTally
{
    private const int MaxNames = 200;
    private const int MaxNotes = 100;

    public const string Others = "(others)";

    private readonly Dictionary<string, (long Applicable, long Affected)> _services = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long Applicable, long Affected)> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _notes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _evidenceOf = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(QualityEvidence Evidence, bool IsSpare)> _evidence = [];
    private int _spare;
    private readonly List<(string Service, LogEntry Entry, string? Note)>? _candidates;
    private readonly QualityRuleContext _context;

    /// <param name="isPart">
    /// The tally belongs to one batch. Its examples are only masked when the merged tally still wants them, because masking
    /// takes longer than most rules.
    /// </param>
    internal RuleTally(QualityRuleContext context, bool isPart = false)
    {
        _context = context;
        _candidates = isPart ? [] : null;
    }

    public long Applicable { get; private set; }

    public long Affected { get; private set; }

    /// <summary>Records that the rule is about but could not judge.</summary>
    public long Unknown { get; private set; }

    public IReadOnlyList<AffectedCount> Services => Sorted(_services);

    /// <summary>By the id of the source.</summary>
    public IReadOnlyList<AffectedCount> Sources => Sorted(_sources);

    /// <summary>What was found and how often, the most frequent first.</summary>
    public IReadOnlyList<(string Note, long Count)> Notes => _notes.OrderByDescending(n => n.Value).ThenBy(n => n.Key, StringComparer.Ordinal).Select(n => (n.Key, n.Value)).ToList();

    /// <summary>In the order of the records. Places that no other service needs are filled with more examples of the same service.</summary>
    public IReadOnlyList<QualityEvidence> Evidence
    {
        get
        {
            var free = _context.Options.EvidenceLimit - (_evidence.Count - _spare);
            return _evidence.Where(e => !e.IsSpare || free-- > 0).Select(e => e.Evidence).ToList();
        }
    }

    public void Add(QualityRecord record, RuleVerdict verdict)
    {
        if (verdict.IsUnknown)
        {
            Unknown++;
        }

        if (!verdict.IsApplicable || _context.IsException(record.Service))
        {
            return;
        }

        Add(record.Service, record.Entry.SourceId, 1, verdict.IsAffected ? 1 : 0, verdict.Note);
        if (!verdict.IsAffected || !WantsEvidence(record.Service))
        {
            return;
        }

        if (_candidates is null)
        {
            AddEvidence(record.Service, _context.EvidenceOf(record.Entry, verdict.Note));
        }
        else
        {
            _candidates.Add((record.Service, record.Entry, verdict.Note));
            Occupy(record.Service);
        }
    }

    /// <param name="service">Null when the counted thing belongs to no single service.</param>
    /// <param name="sourceId">Null when it belongs to no single source.</param>
    public void Add(string? service, string? sourceId, long applicable, long affected, string? note = null)
    {
        if (_context.IsException(service))
        {
            return;
        }

        Applicable += applicable;
        Affected += affected;
        Count(_services, service, applicable, affected);
        Count(_sources, sourceId, applicable, affected);
        if (note is not null && affected > 0)
        {
            Note(note, affected);
        }
    }

    /// <summary>Counts one thing that several services share, for example an operation. The total counts it once.</summary>
    public void AddShared(IEnumerable<string> services, bool isAffected, string? note = null)
    {
        var own = services.Where(s => !_context.IsException(s)).ToList();
        if (own.Count == 0)
        {
            return;
        }

        Applicable++;
        Affected += isAffected ? 1 : 0;
        foreach (var service in own)
        {
            Count(_services, service, 1, isAffected ? 1 : 0);
        }

        if (note is not null && isAffected)
        {
            Note(note, 1);
        }
    }

    public bool WantsEvidence(string? service) => HasOwnPlace(service) || _spare < _context.Options.EvidenceLimit;

    public void AddEvidence(string? service, QualityEvidence evidence)
    {
        if (WantsEvidence(service) && !_context.IsException(service))
        {
            _evidence.Add((evidence, Occupy(service)));
        }
    }

    /// <summary>
    /// A batch does not know how many places are left, so it ignores the common limit. The result is then the same however
    /// the records are divided into batches.
    /// </summary>
    private bool HasOwnPlace(string? service) =>
        _evidenceOf.GetValueOrDefault(service ?? string.Empty) < _context.Options.EvidencePerService && (_candidates is not null || _evidence.Count - _spare < _context.Options.EvidenceLimit);

    /// <returns>True when the service has used its own places already.</returns>
    private bool Occupy(string? service)
    {
        if (!HasOwnPlace(service))
        {
            _spare++;
            return true;
        }

        _evidenceOf[service ?? string.Empty] = _evidenceOf.GetValueOrDefault(service ?? string.Empty) + 1;
        return false;
    }

    /// <summary>Adds the counts of later records.</summary>
    internal void Merge(RuleTally other)
    {
        Applicable += other.Applicable;
        Affected += other.Affected;
        Unknown += other.Unknown;
        foreach (var (name, (applicable, affected)) in other._services)
        {
            Count(_services, name, applicable, affected);
        }

        foreach (var (name, (applicable, affected)) in other._sources)
        {
            Count(_sources, name, applicable, affected);
        }

        foreach (var (note, count) in other._notes)
        {
            Note(note, count);
        }

        foreach (var (service, entry, note) in other._candidates ?? [])
        {
            if (WantsEvidence(service))
            {
                AddEvidence(service, _context.EvidenceOf(entry, note));
            }
        }
    }

    private void Note(string note, long count)
    {
        if (_notes.TryGetValue(note, out var known) || _notes.Count < MaxNotes)
        {
            _notes[note] = known + count;
        }
    }

    private static void Count(Dictionary<string, (long, long)> counts, string? name, long applicable, long affected)
    {
        if (name is null)
        {
            return;
        }

        if (!counts.TryGetValue(name, out var known) && counts.Count >= MaxNames)
        {
            name = Others;
            known = counts.GetValueOrDefault(name);
        }

        counts[name] = (known.Item1 + applicable, known.Item2 + affected);
    }

    private static List<AffectedCount> Sorted(Dictionary<string, (long Applicable, long Affected)> counts) =>
        counts.Select(c => new AffectedCount(c.Key, c.Value.Applicable, c.Value.Affected)).OrderByDescending(c => c.Affected).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>What a rule concludes from all records.</summary>
public sealed record RuleResult
{
    public RuleTally? Tally { get; private init; }

    /// <summary>Why the rule was not evaluated.</summary>
    public string? Reason { get; private init; }

    public bool IsUnavailable { get; private init; }

    /// <summary>The counts are based on a sample or on an estimate.</summary>
    public bool IsEstimated { get; init; }

    /// <summary>What exactly was measured, when the counts alone do not say it.</summary>
    public string? Observation { get; init; }

    public static RuleResult From(RuleTally tally) => new() { Tally = tally };

    /// <summary>The logs contain nothing that the rule is about.</summary>
    public static RuleResult NotApplicable(string reason) => new() { Reason = reason };

    /// <summary>The rule is about these logs, but something that it needs is missing.</summary>
    public static RuleResult Unavailable(string reason) => new() { Reason = reason, IsUnavailable = true };
}
