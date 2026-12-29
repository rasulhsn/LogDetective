using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Relationships;
using LogDetective.Application.Tracing;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;

namespace LogDetective.Application.Clocks;

/// <summary>
/// Finds pairs of records whose real order is known. Only explicit relationships count: records that merely happen at a
/// similar time say nothing about clocks.
/// </summary>
internal sealed class ClockSampleCollector
{
    private readonly ClockOrigin _origin;
    private readonly IReadOnlyDictionary<string, string> _sourceNames;
    private readonly List<(ClockEventPhase Phase, Func<LogEntry, bool> Matches)> _phases = [];
    private readonly IReadOnlyList<string> _messageIds;
    private readonly IReadOnlyList<string> _causationIds;
    private readonly HashSet<string> _causalRules;
    private readonly List<ClockSample> _samples = [];
    private readonly Dictionary<string, List<LogEntry>> _senders = new(StringComparer.Ordinal);
    private readonly List<(string Id, LogEntry Entry, bool IsCausation, string Transaction)> _receivers = [];

    public ClockSampleCollector(
        ClockSettings settings, IReadOnlyList<CorrelationRule> rules, RecordExpressions expressions, ClockOrigin origin, IReadOnlyDictionary<string, string> sourceNames, List<string> notes)
    {
        _origin = origin;
        _sourceNames = sourceNames;
        _messageIds = settings.MessageIdFields;
        _causationIds = settings.CausationIdFields;
        foreach (var rule in settings.EventRules.Where(r => !string.IsNullOrWhiteSpace(r.Condition)))
        {
            try
            {
                var read = expressions.Compile(rule.Condition, _sourceNames);
                _phases.Add((rule.Phase, e => read(e) is true));
            }
            catch (FormatException ex)
            {
                notes.Add($"The event rule '{rule.Condition}' was not used: {ex.Message}");
            }
        }

        // A parent span is no constraint for the times of its records: they are usually written when the span ends.
        _causalRules = rules.Where(r => r is { IsEnabled: true, IsDirected: true, IsUniqueIdentifier: true } && !r.Parts.Any(p => p.TargetFields.Any(f => FieldNames.AreEqual(f.Expression, "parent_span_id"))))
            .Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Exchanges that could not be used because several participants fit.</summary>
    public int Ambiguous { get; private set; }

    public IReadOnlyList<ClockSample> Collect(IReadOnlyList<Transaction> transactions, IReadOnlyCollection<LogEntry> entries, CancellationToken cancellationToken)
    {
        foreach (var transaction in transactions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (transaction.Confirmed.Select(m => _origin.Of(m.Entry)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() < 2)
            {
                continue;
            }

            AddSpans(transaction);
            AddExchange(transaction);
            AddLinks(transaction);
        }

        AddMessages(entries, cancellationToken);
        return _samples;
    }

    // ---- Spans -------------------------------------------------------------------------------------------------

    private void AddSpans(Transaction transaction)
    {
        if (!transaction.Confirmed.Any(m => m.Entry.SpanId is not null))
        {
            return;
        }

        foreach (var parent in TraceBuilder.Build(transaction).Rows.Where(s => s is { IsDurationKnown: true, IsGroup: false }))
        {
            foreach (var child in parent.Children.Where(c => c.IsDurationKnown))
            {
                if (OriginOf(parent) is not { } from || OriginOf(child) is not { } to || Same(from, to))
                {
                    continue;
                }

                var kinds = (Kind(parent), Kind(child));
                var relation = child.Duration > parent.Duration || kinds.Item1 == "producer" || kinds.Item2 == "consumer" ? ClockRelation.OneWay
                    : kinds is ("client", "server") ? ClockRelation.RoundTrip
                    : ClockRelation.Nested;
                TimeSpan? lower = relation == ClockRelation.OneWay ? null : child.End - parent.End;
                var upper = child.Start - parent.Start;
                var basis = relation switch
                {
                    ClockRelation.RoundTrip => "client span and its server span",
                    ClockRelation.Nested => "span inside its parent span",
                    _ => "span started by its parent span",
                };
                Add(new ClockSample(from, to, parent.Start, lower, upper, relation, basis, EntryOf(parent), EntryOf(child), transaction.Id,
                    upper < TimeSpan.Zero ? kinds.Item2 == "consumer" ? ClockContradiction.ConsumerBeforeProducer : ClockContradiction.ChildBeforeParent
                    : relation == ClockRelation.RoundTrip && lower > TimeSpan.Zero ? ClockContradiction.ResponseBeforeRequest : null));
            }
        }

        // One span with records of several clocks (B3 shares the ID between client and server) has no single position.
        string? OriginOf(TraceSpan span)
        {
            var first = _origin.Of(span.Entries[0]);
            return span.Entries.All(e => Same(_origin.Of(e), first)) ? first : null;
        }

        static LogEntry EntryOf(TraceSpan span) => span.Entries.FirstOrDefault(e => SpanTiming.TryRead(e) is not null) ?? span.Entries[0];

        static string? Kind(TraceSpan span) => span.Entries
            .Select(e => (FieldPath.Member(e.Attributes, "span.kind") ?? FieldPath.Member(e.Attributes, "span_kind") ?? FieldPath.Member(e.Attributes, "SpanKind"))?.ToString())
            .FirstOrDefault(k => k is not null)?.ToLowerInvariant().Replace("span_kind_", string.Empty, StringComparison.Ordinal);
    }

    // ---- Requests and responses --------------------------------------------------------------------------------

    /// <summary>
    /// Pairs "sent" and "received" records. Without a span there is no statement who called whom, so a pair is used only
    /// when exactly one arrangement of the participants is possible.
    /// </summary>
    private void AddExchange(Transaction transaction)
    {
        var events = transaction.Confirmed.Where(m => m.Entry.Timestamp is not null)
            .SelectMany(m => _phases.Where(p => p.Phase <= ClockEventPhase.ResponseReceived && p.Matches(m.Entry)).Take(1).Select(p => (p.Phase, m.Entry, Origin: _origin.Of(m.Entry))))
            .ToLookup(e => e.Phase);
        var sent = Single(ClockEventPhase.RequestSent);
        var received = Single(ClockEventPhase.RequestReceived);
        if (sent.Count == 0 || received.Count == 0)
        {
            return;
        }

        var answered = Single(ClockEventPhase.ResponseSent);
        var returned = Single(ClockEventPhase.ResponseReceived);
        var pairs = Arrange([.. sent.Keys], [.. received.Keys]);
        if (pairs.Count == 0)
        {
            Ambiguous++;
            return;
        }

        foreach (var (client, server) in pairs)
        {
            if (sent[client] is not { } request || received[server] is not { } start)
            {
                Ambiguous++;
                continue;
            }

            var upper = start.Timestamp!.Value - request.Timestamp!.Value;
            var response = returned.GetValueOrDefault(client);
            var end = answered.GetValueOrDefault(server);
            TimeSpan? lower = end is not null && response is not null ? end.Timestamp!.Value - response.Timestamp!.Value : null;

            // A response older than its request inside one clock is no matter of two clocks.
            if (lower > upper)
            {
                lower = null;
            }

            Add(new ClockSample(client, server, request.Timestamp.Value, lower, upper, lower is null ? ClockRelation.OneWay : ClockRelation.RoundTrip,
                lower is null ? "request and its arrival" : "request and its response", request, start, transaction.Id,
                upper < TimeSpan.Zero ? ClockContradiction.EffectBeforeCause : lower > TimeSpan.Zero ? ClockContradiction.ResponseBeforeRequest : null));
        }

        // Null marks an origin with several records of the phase.
        Dictionary<string, LogEntry?> Single(ClockEventPhase phase) => events[phase].GroupBy(e => e.Origin, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count() == 1 ? g.First().Entry : null, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The only possible arrangement of callers and callees, or nothing.</summary>
    internal static IReadOnlyList<(string Client, string Server)> Arrange(IReadOnlyList<string> senders, IReadOnlyList<string> receivers)
    {
        var first = senders.Where(s => !receivers.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
        var last = receivers.Where(r => !senders.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        var between = senders.Where(s => receivers.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
        return (first.Count, between.Count, last.Count) switch
        {
            (1, 0, 1) => [(first[0], last[0])],
            (1, 1, 1) => [(first[0], between[0]), (between[0], last[0])],
            (1, 1, 0) => [(first[0], between[0])],
            (0, 1, 1) => [(between[0], last[0])],
            _ => [],
        };
    }

    // ---- Causes and messages -----------------------------------------------------------------------------------

    private void AddLinks(Transaction transaction)
    {
        foreach (var link in transaction.Links.Where(l => _causalRules.Contains(l.Reason)))
        {
            AddOneWay(link.From, link.To, $"rule '{link.Reason}'", ClockContradiction.EffectBeforeCause, transaction.Id);
        }
    }

    private void AddMessages(IReadOnlyCollection<LogEntry> entries, CancellationToken cancellationToken)
    {
        var send = _phases.Where(p => p.Phase == ClockEventPhase.MessageSent).ToList();
        var receive = _phases.Where(p => p.Phase == ClockEventPhase.MessageReceived).ToList();
        foreach (var entry in entries.Where(e => e.Timestamp is not null && e.Attributes.Count > 0))
        {
            if (First(entry, _causationIds) is { } cause)
            {
                _receivers.Add((cause, entry, true, entry.CorrelationId ?? entry.TraceId ?? cause));
            }

            if (First(entry, _messageIds) is not { } id)
            {
                continue;
            }

            if (receive.Any(p => p.Matches(entry)))
            {
                _receivers.Add((id, entry, false, entry.CorrelationId ?? entry.TraceId ?? id));
            }
            else
            {
                (_senders.TryGetValue(id, out var list) ? list : _senders[id] = []).Add(entry);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        foreach (var (id, entry, isCausation, transaction) in _receivers)
        {
            if (!_senders.TryGetValue(id, out var candidates))
            {
                continue;
            }

            // Marked senders are certain. Otherwise the ID must name one record, or its producer is not known.
            var marked = candidates.Where(c => send.Any(p => p.Matches(c))).ToList();
            var cause = marked.Count > 0 ? marked.MinBy(c => c.Timestamp) : isCausation && candidates.Count == 1 ? candidates[0] : null;
            if (cause is null)
            {
                Ambiguous++;
                continue;
            }

            AddOneWay(cause, entry, isCausation ? "message and the record that it caused" : "sent message and its arrival",
                isCausation ? ClockContradiction.EffectBeforeCause : ClockContradiction.ConsumerBeforeProducer, transaction);
        }

        static string? First(LogEntry entry, IReadOnlyList<string> fields)
        {
            foreach (var field in fields)
            {
                if (FieldPath.Member(entry.Attributes, field)?.ToString() is { Length: > 0 } value)
                {
                    return value;
                }
            }

            return null;
        }
    }

    private void AddOneWay(LogEntry cause, LogEntry effect, string basis, ClockContradiction contradiction, string transaction)
    {
        var (from, to) = (_origin.Of(cause), _origin.Of(effect));
        if (cause.Timestamp is { } start && effect.Timestamp is { } end && !Same(from, to))
        {
            Add(new ClockSample(from, to, start, null, end - start, ClockRelation.OneWay, basis, cause, effect, transaction, end < start ? contradiction : null));
        }
    }

    private void Add(ClockSample sample) => _samples.Add(sample);

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
