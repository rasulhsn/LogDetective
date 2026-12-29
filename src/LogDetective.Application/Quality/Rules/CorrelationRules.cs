using LogDetective.Application.Detection;
using LogDetective.Application.Quality.Collectors;
using LogDetective.Application.Quality.Records;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality.Rules;

/// <summary>Whether the records of one request or message can be found together.</summary>
internal static class CorrelationRules
{
    private const string OfOperations = "Records that belong to a request, a message or a job. Records of a starting or stopping application do not count";

    private static readonly FieldRole[] Identifiers =
        [FieldRole.TraceId, FieldRole.SpanId, FieldRole.ParentSpanId, FieldRole.CorrelationId, FieldRole.RequestId, FieldRole.MessageId, FieldRole.CausationId];

    private static readonly HashSet<string> Placeholders = new(StringComparer.OrdinalIgnoreCase)
        { "null", "undefined", "none", "nil", "unknown", "n/a", "na", "-", "string", "empty", "00000000-0000-0000-0000-000000000000", "(null)", "test" };

    public static IReadOnlyList<ILogQualityRule> All { get; } =
    [
        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "COR-001", Category = QualityCategory.Correlation, Severity = QualitySeverity.High, Weight = 4, Applicability = OfOperations + ". Errors have their own rule",
            Title = "Records without an identifier", Description = "The record belongs to an operation but names neither a trace, a correlation, a request nor a message.",
            Impact = "The record cannot be connected with the others of the same request. In parallel processing nobody can tell which request it belongs to.",
            Recommendation = "Put the identifier into the logging context at the start of the request or message, so that every record of it carries the identifier.",
            Verification = "Share of records of operations without any identifier.", Reference = QualityReference.TraceContext, Topic = QualityTopic.Correlation, Related = ["ERR-007", "COR-002", "COR-013"],
        }, r => !r.BelongsToOperation || r.IsError || r.Entry.HasException ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.OperationId is not null)),

        Expected("COR-002", FieldRole.TraceId, "Trace ID", r => r.BelongsToOperation && r.OperationId is not null, OfOperations + ". Only records with another identifier",
            "The trace ID is what tracing tools and other services know. Another identifier does not lead there.", "Take the trace ID of the current activity or span into every record.", QualityReference.TraceContext),

        Expected("COR-003", FieldRole.SpanId, "Span ID", r => r[FieldRole.TraceId] is not null, "Records with a trace ID",
            "The record belongs to a trace, but to no step of it. A waterfall cannot show where it was written.", "Write the ID of the current span next to the trace ID. Integrations of OpenTelemetry do both.", QualityReference.OpenTelemetryLogs),

        new QualityRule(new QualityRuleInfo
        {
            Id = "COR-004", Category = QualityCategory.Correlation, Severity = QualitySeverity.Medium, Limit = 50, Applicability = "Records with a trace ID or a span ID",
            Title = "Trace IDs in another format", Description = "The trace ID or span ID does not have the agreed format.",
            Impact = "Tools for traces ignore or reject the identifier, and the same trace has different names in different services.",
            Recommendation = "Use identifiers of the W3C Trace Context: 32 hexadecimal digits for a trace and 16 for a span. If your system uses another format, enter it in the settings of this rule.",
            Verification = "Share of records with an identifier in another format.", Reference = QualityReference.TraceContext with { IsRequirement = true }, Topic = QualityTopic.Correlation, Related = ["COR-005"],
            Settings =
            [
                new("trace", "Format of a trace ID", DetectorSettingKind.Pattern, "^[0-9a-f]{32}$", "Regular expression"),
                new("span", "Format of a span ID", DetectorSettingKind.Pattern, "^[0-9a-f]{16}$", "Regular expression"),
            ],
        }, c =>
        {
            var (trace, span) = (c.Values.Pattern("trace"), c.Values.Pattern("span"));
            c.Judge(r =>
            {
                var (traceId, spanId) = (r[FieldRole.TraceId], r[FieldRole.SpanId]);
                if ((traceId is null || IsPlaceholder(traceId)) && (spanId is null || IsPlaceholder(spanId)))
                {
                    return RuleVerdict.NotApplicable;
                }

                return traceId is not null && !IsPlaceholder(traceId) && !trace.IsMatch(traceId) ? RuleVerdict.Bad(traceId.Length == 55 && traceId.Count(ch => ch == '-') == 3 ? "trace_id holds a whole traceparent header" : "trace_id")
                    : RuleVerdict.Of(spanId is null || IsPlaceholder(spanId) || span.IsMatch(spanId), "span_id");
            });
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "COR-005", Category = QualityCategory.Correlation, Severity = QualitySeverity.Medium, Weight = 2, Limit = 20, Applicability = "Records with an identifier",
            Title = "Identifiers without a value", Description = "The identifier consists of zeros or is a word such as null or unknown.",
            Impact = "Records of different requests seem to belong together, because they share the empty identifier.",
            Recommendation = "Leave the field out when there is no identifier, and find out why the context was empty.",
            Verification = "Share of records with such an identifier.", Reference = QualityReference.TraceContext, Topic = QualityTopic.Correlation, Related = ["COR-004"],
        }, r =>
        {
            var found = false;
            foreach (var role in Identifiers)
            {
                if (r[role] is not { } id)
                {
                    continue;
                }

                found = true;
                if (role != FieldRole.ParentSpanId && IsPlaceholder(id))
                {
                    return RuleVerdict.Bad($"{FieldRoles.NameOf(role)} is {(id.All(ch => ch is '0' or '-') ? "zero" : $"'{id}'")}");
                }
            }

            return found ? RuleVerdict.Good : RuleVerdict.NotApplicable;
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "COR-006", Category = QualityCategory.Correlation, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.Aggregate, IsHeuristic = true, Limit = 20, Unit = "identifiers", Applicability = "Identifiers of operations",
            Title = "Identifiers that are used for too long", Description = "One identifier occurs over a long period or in very many records.",
            Impact = "Several operations are probably mixed under one identifier, so a search for one of them returns all.",
            Recommendation = "Create a new identifier for every request or message. A thread or connection that is used again often keeps the old one.",
            Verification = "Share of identifiers that exceed one of the settings.", Topic = QualityTopic.Correlation, Related = ["COR-005"],
            Settings =
            [
                new("period", "Longest period", DetectorSettingKind.Duration, "24h", "Between the first and the last record of an identifier"),
                new("records", "Most records", DetectorSettingKind.Number, "10000", "Records with the same identifier", 2),
            ],
        }, c =>
        {
            var identifiers = c.Share(() => new IdentifierCollector());
            var (period, records) = (c.Values.Duration("period").Ticks, c.Values.Count("records"));
            var examples = new List<(string Service, QualityEvidence Evidence)>();
            c.JudgeInOrder(r =>
            {
                // The first record that breaks a limit is the example. The counting happens at the end.
                if (examples.Count < 10 && identifiers.Current is { } use && use.Count > 1 && (use.Count == records + 1 || (use.Last - use.First > period && r.Entry.Timestamp?.UtcTicks == use.Last)))
                {
                    examples.Add((r.Service, c.EvidenceOf(r.Entry)));
                }

                return RuleVerdict.NotApplicable;
            });
            c.Finish(_ =>
            {
                var tally = c.NewTally();
                var services = identifiers.Services.GroupBy(s => s.Value).ToDictionary(g => g.Key, g => g.First().Key);
                foreach (var use in identifiers.Uses.Values)
                {
                    var note = use.Last - use.First > period ? "too long" : use.Count > records ? "too many records" : null;
                    tally.AddShared(ServicesOf(use.Services, services), note is not null, note);
                }

                examples.ForEach(e => tally.AddEvidence(e.Service, e.Evidence));
                return RuleResult.From(tally) with { IsEstimated = identifiers.IsLimited };
            });
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "COR-007", Category = QualityCategory.Correlation, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Transaction, Cost = QualityRuleCost.High, IsHeuristic = true, Tolerated = 5, Limit = 80, Unit = "spans",
            Applicability = "Spans that name a parent, in operations that do not begin where the logs begin",
            Title = "Spans whose parent was not found", Description = "A span names a parent span that no loaded record belongs to.",
            Impact = "The trace falls into pieces. It is not visible who called this step.",
            Recommendation = "Load the logs of the calling service as well. If they are loaded, let it write at least one record per span, and pass the traceparent header on.",
            Verification = "Share of spans with a parent that has no record. A parent that never writes a record looks the same as one that is not loaded.", Reference = QualityReference.TraceContext, Topic = QualityTopic.Correlation, Related = ["COR-008"],
        }, c => c.Finish(facts => ForSpans(c, facts, "without a parent", (span, all) => span.Parents.All(p => !all.Contains(p)), span => span.Parents.Count > 0))),

        new QualityRule(new QualityRuleInfo
        {
            Id = "COR-008", Category = QualityCategory.Correlation, Severity = QualitySeverity.High, Level = QualityRuleLevel.Transaction, Cost = QualityRuleCost.High, IsHeuristic = true, Weight = 2, Limit = 60, Unit = "operations",
            Applicability = "Operations with several records, a correlation ID and trace IDs",
            Title = "Operations with several trace IDs", Description = "Records with the same correlation ID have different trace IDs.",
            Impact = "Each trace shows only a part of the operation. The trace ID was probably not passed on between two services.",
            Recommendation = "Pass the traceparent header on with every call and with every message. Check proxies and queues that drop unknown headers.",
            Verification = "Share of such operations with more than one trace ID.", Reference = QualityReference.TraceContext, Topic = QualityTopic.Correlation, Related = ["COR-007", "COR-009"],
        }, c => c.Finish(facts => ReadinessRules.ForOperations(c, facts, o =>
        {
            var traced = o.Records.Where(r => r[FieldRole.TraceId] is { } id && !IsPlaceholder(id) && r[FieldRole.CorrelationId] is not null).ToList();
            if (traced.Count < 2)
            {
                return (null, null, null);
            }

            var second = traced.Find(r => !traced[0][FieldRole.TraceId]!.Equals(r[FieldRole.TraceId], StringComparison.OrdinalIgnoreCase));
            return (second is not null, second is null ? null : second.Service == traced[0].Service ? $"inside of {second.Service}" : $"between {traced[0].Service} and {second.Service}", second);
        }))),

        QualityRule.ForAll<IdentifierCollector>(new QualityRuleInfo
        {
            Id = "COR-009", Category = QualityCategory.Correlation, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.CrossSource, IsHeuristic = true, Weight = 2, Unit = "services", Applicability = "Services that write identifiers, when there are at least two",
            Title = "Services that share no identifier with others", Description = "None of the identifiers of the service occurs in the records of another service.",
            Impact = "A request cannot be followed into or out of this service.",
            Recommendation = "Accept the identifier of the caller instead of creating a new one, and pass it on. A service that nobody calls is a harmless reason.",
            Verification = "Share of services without a shared identifier.", Reference = QualityReference.TraceContext, Topic = QualityTopic.Correlation, Related = ["COR-008"],
        }, (c, identifiers) =>
        {
            if (identifiers.Services.Count < 2)
            {
                return RuleResult.NotApplicable("Fewer than two services write identifiers.");
            }

            var shared = identifiers.Uses.Values.Where(u => (u.Services & (u.Services - 1)) != 0).Aggregate(0UL, (all, u) => all | u.Services);
            var tally = c.NewTally();
            foreach (var (service, bit) in identifiers.Services.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
            {
                tally.Add(service, null, 1, (shared & (1UL << bit)) == 0 ? 1 : 0, service);
            }

            return RuleResult.From(tally) with { IsEstimated = identifiers.IsLimited };
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "COR-010", Category = QualityCategory.Correlation, Severity = QualitySeverity.Medium, Applicability = "Records about messages of a queue or topic that have another identifier. Those without any have their own rule",
            Title = "Messages without a message ID", Description = "The record names a queue or topic but not the ID of the message.",
            Impact = "A message that was delivered twice, late or never cannot be told from the others.",
            Recommendation = "Write the message ID when a message is published and when it is consumed.",
            Verification = "Share of records about messages without a message ID.", Reference = QualityReference.OpenTelemetryConventions, Topic = QualityTopic.Correlation, Related = ["COR-011"], RequiredFields = [FieldRole.MessageId],
        }, r => r.IsUnreadable || r.IsLifecycle || r[FieldRole.Messaging] is null || r.OperationId is null ? RuleVerdict.NotApplicable : RuleVerdict.Of(r[FieldRole.MessageId] is not null)),

        Expected("COR-011", FieldRole.CausationId, "Causation ID", r => r.IsMessaging && !r.IsLifecycle, "Records about messages",
            "It is not visible which message caused this one, so a chain of events cannot be followed backwards.", "Copy the ID of the message that is being handled into every message that is published from there.", null),

        new QualityRule(new QualityRuleInfo
        {
            Id = "COR-012", Category = QualityCategory.Correlation, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.Transaction, Cost = QualityRuleCost.High, Limit = 20, Unit = "spans", Applicability = "Spans that name a parent",
            Title = "Contradicting parents", Description = "A span names itself as its parent, or its records name different parents.",
            Impact = "The order of the calls cannot be reconstructed.",
            Recommendation = "Take span and parent from the same activity, and do not store the parent in a field that lives longer than the span.",
            Verification = "Share of spans with a contradiction.", Reference = QualityReference.OpenTelemetryLogs, Topic = QualityTopic.Correlation,
        }, c => c.Finish(facts => ForSpans(c, facts, "contradicts itself", (span, _) => span.Parents.Count > 1 || span.Parents.Contains(span.Id), span => span.Parents.Count > 0, includeCut: true))),

        QualityRule.ForAll<ServiceCollector>(new QualityRuleInfo
        {
            Id = "COR-013", Category = QualityCategory.Correlation, Severity = QualitySeverity.High, Level = QualityRuleLevel.Source, IsHeuristic = true, Weight = 3, Unit = "services", Applicability = "Services with enough records, except those whose records show that they belong to requests or messages: there every record is counted by its own rule",
            Title = "Services without any identifier", Description = "No record of the service contains an identifier of a trace, a request or a message.",
            Impact = "Records can only be connected by their time. As soon as two requests run at once, this is guesswork.",
            Recommendation = "Introduce a trace or correlation ID and write it with every record of an operation.",
            Verification = "Share of services in which no record has an identifier.", Reference = QualityReference.TraceContext, Topic = QualityTopic.Correlation, Related = ["COR-001"],
        }, (c, services) =>
        {
            var tally = c.NewTally();
            FieldRole[] roles = [FieldRole.TraceId, FieldRole.CorrelationId, FieldRole.RequestId, FieldRole.MessageId, FieldRole.CausationId];
            foreach (var s in services.Services.Where(s => s.Understood >= c.Profile.MinimumSample))
            {
                var hasNone = roles.All(role => s.Roles[(int)role] == 0);
                if (hasNone && s.InOperations > 0)
                {
                    continue;
                }

                tally.Add(s.Name, null, 1, hasNone ? 1 : 0, s.Name);
                if (hasNone && s.LastEntry is { } example)
                {
                    tally.AddEvidence(s.Name, c.EvidenceOf(example));
                }
            }

            return RuleResult.From(tally);
        }),
    ];

    internal static bool IsPlaceholder(string id) => id.Length == 0 || Placeholders.Contains(id) || id.AsSpan().IndexOfAnyExcept('0', '-') < 0;

    /// <summary>A rule about a field that only counts when the profile expects the field.</summary>
    private static QualityRule Expected(
        string id, FieldRole role, string name, Func<QualityRecord, bool> isApplicable, string applicability, string impact, string recommendation, QualityReference? reference)
    {
        var info = new QualityRuleInfo
        {
            Id = id, Category = QualityCategory.Correlation, Severity = QualitySeverity.Medium, Weight = 2, Applicability = applicability + ". The profile must expect the field", RequiredFields = [role],
            Title = $"{name} is missing", Description = $"The profile expects {FieldRoles.NameOf(role)}, and the record does not have it.",
            Impact = impact, Recommendation = recommendation, Verification = $"Share of these records without {FieldRoles.NameOf(role)}.", Reference = reference, Topic = QualityTopic.Correlation, Related = ["COR-001"],
        };
        return new QualityRule(info, c => ContextRules.JudgeExpected(c, role, r => !r.IsUnreadable && isApplicable(r)));
    }

    private static IEnumerable<string> ServicesOf(ulong bits, Dictionary<int, string> names)
    {
        for (; bits != 0; bits &= bits - 1)
        {
            if (names.TryGetValue(System.Numerics.BitOperations.TrailingZeroCount(bits), out var name))
            {
                yield return name;
            }
        }
    }

    private sealed record Span(string Id, HashSet<string> Parents, QualityRecord Example);

    private static RuleResult ForSpans(QualityRuleContext c, QualityFacts facts, string note, Func<Span, HashSet<string>, bool> isAffected, Func<Span, bool> isApplicable, bool includeCut = false)
    {
        if (facts.Operations.Problem is { } problem)
        {
            return RuleResult.NotApplicable(problem);
        }

        var tally = c.NewTally();
        foreach (var operation in facts.Operations.Operations.Where(o => includeCut || !o.IsCutAtStart))
        {
            var spans = new Dictionary<string, Span>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in operation.Records)
            {
                if (record[FieldRole.SpanId] is { } id && !IsPlaceholder(id))
                {
                    var span = spans.TryGetValue(id, out var known) ? known : spans[id] = new Span(id, new HashSet<string>(StringComparer.OrdinalIgnoreCase), record);
                    if (record[FieldRole.ParentSpanId] is { } parent && !IsPlaceholder(parent))
                    {
                        span.Parents.Add(parent);
                    }
                }
            }

            var all = spans.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var span in spans.Values.Where(isApplicable))
            {
                var isBad = isAffected(span, all);
                tally.Add(span.Example.Service, span.Example.Entry.SourceId, 1, isBad ? 1 : 0, $"{span.Example.Service}: {note}");
                if (isBad && tally.WantsEvidence(span.Example.Service))
                {
                    tally.AddEvidence(span.Example.Service, c.EvidenceOf(span.Example.Entry, note));
                }
            }
        }

        return tally.Applicable > 0 ? RuleResult.From(tally) with { IsEstimated = facts.Operations.IsSample } : RuleResult.NotApplicable("No record names a parent span.");
    }
}
