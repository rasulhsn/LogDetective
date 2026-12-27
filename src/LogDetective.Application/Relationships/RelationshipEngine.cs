using LogDetective.Application.Definitions;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Domain.Correlation;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;

namespace LogDetective.Application.Relationships;

/// <summary>
/// Reconstructs transactions from records of any source. Records that share an identifier of one operation form the
/// confirmed core. Shared values that are not unique only connect cores with an inferred, scored relationship; they never
/// merge them, so a guess cannot change what is reported about a transaction.
/// </summary>
public sealed class RelationshipEngine(RecordExpressions expressions)
{
    /// <param name="sourceNames">Source names by id, used by rules that apply to one source.</param>
    public RelationshipResult Analyze(
        IReadOnlyCollection<LogEntry> entries, IReadOnlyList<CorrelationRule> rules, RelationshipSettings settings,
        IReadOnlyDictionary<string, string> sourceNames, CancellationToken cancellationToken)
    {
        var notes = new List<string>();
        var compiled = rules.Where(r => r.IsEnabled && r.Parts.Count > 0).Select(r => Compile(r, sourceNames, notes)).OfType<CompiledRule>().ToList();
        var corrections = settings.ClockCorrections.GroupBy(c => c.Origin, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().Correction, StringComparer.OrdinalIgnoreCase);
        var records = entries.Select(e => new Record(e, Correct(e, corrections, sourceNames)))
            .OrderBy(r => r.Time ?? DateTimeOffset.MaxValue).ThenBy(r => r.Entry.SourceId, StringComparer.Ordinal).ToList();

        var sets = new DisjointSets(records.Count);
        var hasIdentifier = new bool[records.Count];
        var identifiers = new Dictionary<int, SortedSet<string>>();
        var links = new List<Link>();
        var issues = new List<(int Record, TransactionIssue Issue)>();
        var inferred = new List<SharedValue>();
        foreach (var rule in compiled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bySource = Index(records, rule, target: false);
            if (rule.Rule.IsDirected)
            {
                AddLinks(rule, bySource, Index(records, rule, target: true));
                continue;
            }

            foreach (var (value, members) in bySource)
            {
                foreach (var cluster in Split(records, members, rule.Rule.Window))
                {
                    if (!rule.Rule.IsUniqueIdentifier)
                    {
                        inferred.Add(new SharedValue(rule.Rule, value, cluster));
                        continue;
                    }

                    foreach (var index in cluster)
                    {
                        hasIdentifier[index] = true;
                        sets.Union(cluster[0], index);
                    }

                    AddIdentifier(cluster[0], $"{rule.Rule.Name}: {value}");
                }
            }
        }

        // Records without an identifier of their own can still be reached through an inferred relationship.
        var transactions = Assemble();
        return new RelationshipResult(transactions, hasIdentifier.Count(h => !h), ObserveClocks(records, links), notes);

        void AddIdentifier(int record, string text)
        {
            if (!identifiers.TryGetValue(record, out var set))
            {
                identifiers[record] = set = new SortedSet<string>(StringComparer.Ordinal);
            }

            set.Add(text);
        }

        void AddLinks(CompiledRule rule, Dictionary<string, List<int>> causes, Dictionary<string, List<int>> effects)
        {
            foreach (var (value, members) in effects)
            {
                if (!causes.TryGetValue(value, out var candidates))
                {
                    if (rule.Rule.IsUniqueIdentifier)
                    {
                        issues.Add((members[0], new TransactionIssue(TransactionIssueKind.MissingParent,
                            $"{rule.Rule.Name}: '{value[(value.LastIndexOf(Separator) + 1)..]}' is referred to by {Count(members.Count, "record")}, but it was not found in the loaded records.")));
                    }

                    continue;
                }

                foreach (var effect in members)
                {
                    // A cause can have several records; the last one before the effect is the closest evidence.
                    var others = candidates.Where(c => c != effect).ToList();
                    var cause = others.LastOrDefault(c => records[c].Time <= records[effect].Time, others.FirstOrDefault(-1));
                    if (cause < 0)
                    {
                        continue;
                    }

                    if (rule.Rule.Window is { } window && (records[effect].Time - records[cause].Time)?.Duration() > window)
                    {
                        continue;
                    }

                    links.Add(new Link(cause, effect, rule.Rule, value));
                    if (rule.Rule.IsUniqueIdentifier)
                    {
                        hasIdentifier[cause] = hasIdentifier[effect] = true;
                        sets.Union(cause, effect);
                    }
                    else
                    {
                        inferred.Add(new SharedValue(rule.Rule, value, [cause, effect]));
                    }
                }
            }

            if (rule.Rule.IsUniqueIdentifier)
            {
                foreach (var cycle in FindCycles(records, rule, causes))
                {
                    issues.Add((cycle.Record, new TransactionIssue(TransactionIssueKind.Cycle, $"{rule.Rule.Name}: circular reference {cycle.Path}. The records contradict each other.")));
                }
            }
        }

        List<Transaction> Assemble()
        {
            var cores = new Dictionary<int, List<int>>();
            for (var i = 0; i < records.Count; i++)
            {
                if (hasIdentifier[i])
                {
                    var root = sets.Find(i);
                    (cores.TryGetValue(root, out var list) ? list : cores[root] = []).Add(i);
                }
            }

            int CoreOf(int record) => hasIdentifier[record] ? sets.Find(record) : -1 - record;
            var neighbours = Connect(inferred, CoreOf, settings, notes);
            var identifiersByCore = identifiers.GroupBy(p => CoreOf(p.Key)).ToDictionary(g => g.Key, g => g.SelectMany(p => p.Value).Distinct().Order(StringComparer.Ordinal).ToList());
            var issuesByCore = issues.ToLookup(p => CoreOf(p.Record), p => p.Issue);
            var linksByCore = links.Where(l => l.Rule.IsUniqueIdentifier).ToLookup(l => CoreOf(l.From));
            var result = new List<Transaction>(cores.Count);
            foreach (var (core, members) in cores)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var names = identifiersByCore.GetValueOrDefault(core, []);
                var own = issuesByCore[core].Distinct().ToList();
                var undated = members.Count(m => records[m].Time is null);
                if (undated > 0)
                {
                    own.Add(new TransactionIssue(TransactionIssueKind.WithoutTimestamp, $"{Count(undated, "record")} without a timestamp; the position in the transaction is unknown."));
                }

                result.Add(new Transaction
                {
                    Id = names.FirstOrDefault() ?? $"{records[members[0]].Entry.SourceId}/{records[members[0]].Entry.RecordId}",
                    Identifiers = names,
                    Confirmed = members.Select(m => new TransactionMember(records[m].Entry, records[m].Time, RelationshipKind.Confirmed, 1, 0, names.FirstOrDefault() ?? "Direct reference")).ToList(),
                    Inferred = Follow(core, neighbours, settings)
                        .SelectMany(r => (r.Core < 0 ? [-1 - r.Core] : cores[r.Core]).Select(m => new TransactionMember(records[m].Entry, records[m].Time, RelationshipKind.Inferred, r.Score, r.Hops, r.Reason)))
                        .ToList(),
                    Links = linksByCore[core].Select(l => new TransactionLink(records[l.From].Entry, records[l.To].Entry, RelationshipKind.Confirmed, l.Rule.Name)).ToList(),
                    Issues = own,
                    Services = members.Select(m => records[m].Entry.ServiceName ?? sourceNames.GetValueOrDefault(records[m].Entry.SourceId, records[m].Entry.SourceId)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    Start = records[members[0]].Time,
                    End = members.Select(m => records[m].Time).Max(),
                    ErrorCount = members.Count(m => records[m].Entry.Severity is LogSeverity.Error or LogSeverity.Critical),
                });
            }

            return result.OrderBy(t => t.Start ?? DateTimeOffset.MaxValue).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();
        }
    }

    // ---- Matching ----------------------------------------------------------------------------------------------

    private const char Separator = '\u001f';

    private CompiledRule? Compile(CorrelationRule rule, IReadOnlyDictionary<string, string> sourceNames, List<string> notes)
    {
        try
        {
            return new CompiledRule(rule, rule.Parts.Select(p => Compile(p.Fields)).ToList(),
                rule.Parts.Select(p => Compile(p.TargetFields.Count > 0 ? p.TargetFields : p.Fields)).ToList());
        }
        catch (FormatException ex)
        {
            notes.Add($"The rule '{rule.Name}' was not used: {ex.Message}");
            return null;
        }

        Func<LogEntry, string?> Compile(IReadOnlyList<CorrelationField> fields)
        {
            if (fields.Count == 0)
            {
                throw new FormatException("a part has no field.");
            }

            var readers = fields.Select(f => (f.Origin, Read: expressions.Compile(f.Expression, sourceNames))).ToList();
            return entry =>
            {
                foreach (var (origin, read) in readers)
                {
                    if ((origin is null || IsFrom(entry, origin, sourceNames)) && Values.ToText(read(entry)) is { } text && IdentifierNormalizer.Normalize(text) is { } value)
                    {
                        return value;
                    }
                }

                return null;
            };
        }
    }

    private static bool IsFrom(LogEntry entry, string origin, IReadOnlyDictionary<string, string> sourceNames) =>
        origin.Equals(entry.ServiceName, StringComparison.OrdinalIgnoreCase) ||
        origin.Equals(sourceNames.GetValueOrDefault(entry.SourceId, entry.SourceId), StringComparison.OrdinalIgnoreCase);

    private static DateTimeOffset? Correct(LogEntry entry, Dictionary<string, TimeSpan> corrections, IReadOnlyDictionary<string, string> sourceNames)
    {
        if (entry.Timestamp is not { } time || corrections.Count == 0)
        {
            return entry.Timestamp;
        }

        return (entry.ServiceName is { } service && corrections.TryGetValue(service, out var correction)) ||
               corrections.TryGetValue(sourceNames.GetValueOrDefault(entry.SourceId, entry.SourceId), out correction)
            ? time + correction
            : time;
    }

    private static Dictionary<string, List<int>> Index(List<Record> records, CompiledRule rule, bool target)
    {
        var parts = target ? rule.Target : rule.Source;
        var index = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < records.Count; i++)
        {
            if (KeyOf(records[i].Entry, parts) is { } key)
            {
                (index.TryGetValue(key, out var list) ? list : index[key] = []).Add(i);
            }
        }

        return index;
    }

    private static string? KeyOf(LogEntry entry, IReadOnlyList<Func<LogEntry, string?>> parts)
    {
        if (parts.Count == 1)
        {
            return parts[0](entry);
        }

        var values = new string[parts.Count];
        for (var p = 0; p < parts.Count; p++)
        {
            if (parts[p](entry) is not { } value)
            {
                return null;
            }

            values[p] = value;
        }

        return string.Join(Separator, values);
    }

    /// <summary>Splits records with the same value where the time between two of them exceeds the window.</summary>
    private static IEnumerable<List<int>> Split(List<Record> records, List<int> members, TimeSpan? window)
    {
        if (window is null)
        {
            return [members];
        }

        var clusters = new List<List<int>>();
        DateTimeOffset? previous = null;
        foreach (var member in members)
        {
            // Undated records come last. Which group they belong to is unknown when there is more than one.
            if (records[member].Time is not { } time)
            {
                if (clusters.Count == 1)
                {
                    clusters[0].Add(member);
                }

                continue;
            }

            if (previous is null || time - previous > window)
            {
                clusters.Add([]);
            }

            clusters[^1].Add(member);
            previous = time;
        }

        return clusters;
    }

    // ---- Inferred relationships --------------------------------------------------------------------------------

    /// <summary>
    /// Relationships between cores. A value shared by many operations says less about any two of them, so the weight is
    /// divided by the number of the others.
    /// </summary>
    private static Dictionary<int, List<(int Core, double Score, string Reason)>> Connect(
        List<SharedValue> shared, Func<int, int> coreOf, RelationshipSettings settings, List<string> notes)
    {
        var result = new Dictionary<int, List<(int, double, string)>>();
        var tooCommon = 0;
        foreach (var item in shared)
        {
            var cores = item.Records.Select(coreOf).Distinct().ToList();
            if (cores.Count < 2)
            {
                continue;
            }

            if (cores.Count > settings.MaxSharedBy)
            {
                tooCommon++;
                continue;
            }

            var score = Math.Clamp(item.Rule.Weight, 0, 1) / (cores.Count - 1);
            if (score < settings.MinimumScore)
            {
                continue;
            }

            var reason = $"{item.Rule.Name}: {item.Value.Replace(Separator.ToString(), ", ", StringComparison.Ordinal)}";
            foreach (var a in cores)
            {
                foreach (var b in cores.Where(b => b != a))
                {
                    (result.TryGetValue(a, out var list) ? list : result[a] = []).Add((b, score, reason));
                }
            }
        }

        if (tooCommon > 0)
        {
            notes.Add($"{Count(tooCommon, "value")} shared by more than {settings.MaxSharedBy} operations did not relate anything.");
        }

        return result;
    }

    /// <summary>Follows relationships from the best score down, so each operation is reached on its strongest path.</summary>
    private static List<(int Core, double Score, int Hops, string Reason)> Follow(
        int start, Dictionary<int, List<(int Core, double Score, string Reason)>> neighbours, RelationshipSettings settings)
    {
        var result = new List<(int, double, int, string)>();
        var visited = new HashSet<int>();
        var queue = new PriorityQueue<(int Core, double Score, int Hops, string Reason), double>();
        queue.Enqueue((start, 1, 0, string.Empty), -1);
        while (queue.TryDequeue(out var current, out _))
        {
            // Circular relationships end here.
            if (!visited.Add(current.Core))
            {
                continue;
            }

            if (current.Hops > 0)
            {
                result.Add(current);
            }

            if (current.Hops >= settings.MaxHops)
            {
                continue;
            }

            foreach (var (core, score, reason) in neighbours.GetValueOrDefault(current.Core, []))
            {
                var total = current.Score * score;
                if (total >= settings.MinimumScore && !visited.Contains(core))
                {
                    queue.Enqueue((core, total, current.Hops + 1, current.Hops == 0 ? reason : $"{current.Reason} → {reason}"), -total);
                }
            }
        }

        return result;
    }

    // ---- Checks ------------------------------------------------------------------------------------------------

    /// <summary>Finds identifiers that are, directly or through others, their own cause.</summary>
    private static List<(int Record, string Path)> FindCycles(List<Record> records, CompiledRule rule, Dictionary<string, List<int>> causes)
    {
        // Each identifier has the causes its records name.
        var parents = new Dictionary<string, (string Parent, int Record)>(StringComparer.Ordinal);
        foreach (var (key, members) in causes)
        {
            foreach (var member in members)
            {
                if (KeyOf(records[member].Entry, rule.Target) is { } parent)
                {
                    parents.TryAdd(key, (parent, member));
                }
            }
        }

        var cycles = new List<(int, string)>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var start in parents.Keys)
        {
            var path = new List<string>();
            var onPath = new HashSet<string>(StringComparer.Ordinal);
            var current = start;
            while (!done.Contains(current) && parents.TryGetValue(current, out var next))
            {
                if (!onPath.Add(current))
                {
                    var loop = path.Skip(path.IndexOf(current)).Append(current).Select(k => k[(k.LastIndexOf(Separator) + 1)..]);
                    cycles.Add((next.Record, string.Join(" → ", loop)));
                    break;
                }

                path.Add(current);
                current = next.Parent;
            }

            done.UnionWith(path);
        }

        return cycles;
    }

    private static List<ClockObservation> ObserveClocks(List<Record> records, List<Link> links) => links
        .Where(l => l.Rule.IsUniqueIdentifier)
        .Select(l => (Cause: records[l.From], Effect: records[l.To]))
        .Select(l => (CauseOrigin: Origin(l.Cause.Entry), EffectOrigin: Origin(l.Effect.Entry), Early: StartOf(l.Cause) - StartOf(l.Effect)))
        .Where(l => l.Early > TimeSpan.Zero && l.CauseOrigin != l.EffectOrigin)
        .GroupBy(l => (l.CauseOrigin, l.EffectOrigin))
        .Select(g => new ClockObservation(g.Key.CauseOrigin, g.Key.EffectOrigin, g.Count(), g.Max(l => l.Early!.Value)))
        .OrderByDescending(o => o.LargestDifference)
        .ToList();

    /// <summary>
    /// A record is usually written when its operation ends, so a parent is written after its children. Only a known start
    /// can show that an effect began before its cause.
    /// </summary>
    private static DateTimeOffset? StartOf(Record record) => SpanTiming.TryRead(record.Entry) is { } timing
        ? timing.Start is { } start ? start + (record.Time - record.Entry.Timestamp ?? TimeSpan.Zero) : record.Time - timing.Duration
        : null;

    private static string Origin(LogEntry entry) => entry.ServiceName ?? entry.SourceId;

    private static string Count(int count, string noun) => $"{count:N0} {noun}{(count == 1 ? string.Empty : "s")}";

    private sealed record Record(LogEntry Entry, DateTimeOffset? Time);

    private sealed record CompiledRule(CorrelationRule Rule, IReadOnlyList<Func<LogEntry, string?>> Source, IReadOnlyList<Func<LogEntry, string?>> Target);

    private sealed record Link(int From, int To, CorrelationRule Rule, string Value);

    private sealed record SharedValue(CorrelationRule Rule, string Value, List<int> Records);

    private sealed class DisjointSets(int count)
    {
        private readonly int[] _parent = [.. Enumerable.Range(0, count)];

        public int Find(int item)
        {
            while (_parent[item] != item)
            {
                _parent[item] = _parent[_parent[item]];
                item = _parent[item];
            }

            return item;
        }

        /// <summary>The smaller index stays the root, which keeps results independent of the order of the rules.</summary>
        public void Union(int a, int b)
        {
            (a, b) = (Find(a), Find(b));
            _parent[Math.Max(a, b)] = Math.Min(a, b);
        }
    }
}
