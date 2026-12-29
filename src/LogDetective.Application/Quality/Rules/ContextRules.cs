using LogDetective.Application.Detection;
using LogDetective.Application.Fields;
using LogDetective.Application.Quality.Collectors;
using LogDetective.Application.Quality.Records;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality.Rules;

/// <summary>Whether a record can be understood on its own, without asking the person who wrote it.</summary>
internal static class ContextRules
{
    /// <summary>Names of durations that do not say which unit they have.</summary>
    private static readonly HashSet<string> DurationsWithoutUnit = new(FieldNameComparer.Instance)
        { "duration", "elapsed", "latency", "took", "response_time", "processing_time", "execution_time", "elapsed_time", "time" };

    public static IReadOnlyList<ILogQualityRule> All { get; } =
    [
        Expected("CTX-001", FieldRole.Service, "Service name", QualitySeverity.High, 3, null,
            "Records of several applications cannot be told apart once they are in one place.", "Set the name of the service once in the configuration of the logging library or of the collector."),
        Expected("CTX-002", FieldRole.Environment, "Environment", QualitySeverity.Medium, 1, null,
            "A record of a test system can be taken for one of production.", "Write the environment as a field of every record."),
        Expected("CTX-003", FieldRole.Version, "Version of the application", QualitySeverity.Medium, 1, null,
            "It cannot be seen whether an error came with a new version.", "Write the version of the build as a field of every record."),
        Expected("CTX-004", FieldRole.Host, "Host name", QualitySeverity.Low, 1, null,
            "A problem of a single machine looks like a problem of the service.", "Let the logging library or the collector add the name of the host."),
        Expected("CTX-005", FieldRole.Container, "Container or pod", QualitySeverity.Low, 1, null,
            "The instance that wrote the record cannot be found in the orchestrator.", "Let the collector add the metadata of the container."),
        Expected("CTX-006", FieldRole.Operation, "Name of the operation", QualitySeverity.Medium, 2, r => r.BelongsToOperation,
            "Records cannot be grouped by what the application was doing.", "Write a fixed name for the use case, the job or the handler, without values in it."),
        Expected("CTX-007", FieldRole.EventId, "Event ID", QualitySeverity.Low, 1, r => !r.IsLifecycle,
            "An event can only be found through the wording of its message, which changes.", "Give events that you search for or alert on a fixed ID or name."),
        Expected("CTX-008", FieldRole.Endpoint, "Endpoint", QualitySeverity.Medium, 2, r => r.IsHttp,
            "It is not visible which address was called.", "Write the route, best with placeholders for values: /orders/{id}."),
        Expected("CTX-009", FieldRole.HttpMethod, "HTTP method", QualitySeverity.Low, 1, r => r.IsHttp,
            "Reading and changing the same address cannot be told apart.", "Write the method next to the route."),
        Expected("CTX-010", FieldRole.HttpStatus, "HTTP status", QualitySeverity.Medium, 2, r => r.IsHttp && (r.SaysSuccess || r.SaysFailure || r[FieldRole.Duration] is not null),
            "The record says that a request ended, but not how.", "Write the status code as a number in its own field."),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "CTX-011", Category = QualityCategory.Context, Severity = QualitySeverity.Medium, Weight = 2, Limit = 30, Applicability = "Records that could be read",
            Title = "Empty messages", Description = "The record has no message.",
            Impact = "Only the fields tell what happened, and only somebody who knows them understands it.",
            Recommendation = "Write a short sentence with every event, even when all values are in fields.",
            Verification = "Share of records without a message.", Reference = QualityReference.OpenTelemetryLogs, Topic = QualityTopic.Context,
        }, r => r.IsUnreadable ? RuleVerdict.NotApplicable : RuleVerdict.Of(!string.IsNullOrWhiteSpace(r.Entry.Body) && !(r.IsJson && ReferenceEquals(r.Entry.Body, r.Entry.RawRecord)))),

        new QualityRule(new QualityRuleInfo
        {
            Id = "CTX-012", Category = QualityCategory.Context, Severity = QualitySeverity.Low, IsHeuristic = true, Tolerated = 1, Limit = 40, Applicability = "Records below the level Error",
            Title = "Messages that say nothing", Description = "The whole message is a word such as \"done\", \"ok\" or \"here\".",
            Impact = "Nobody but its author knows what was done, and in half a year not even the author.",
            Recommendation = "Say what was done and to what: \"Imported {Count} orders from {File}\".",
            Verification = "Share of records whose whole message matches the pattern.", Topic = QualityTopic.Context, Related = ["ERR-008"],
            Settings =
            [
                new("pattern", "Messages without content", DetectorSettingKind.Pattern,
                    @"^\W*(ok(ay)?|done|test(ing)?|here|success(ful)?|start(ed|ing)?|end(ed)?|begin|finish(ed)?|complete(d)?|processing|info|debug|hello( world)?|log|message|enter(ed|ing)?|exit(ed|ing)?|called|true|false|\d+)?\W*$", "The whole message must match"),
            ],
        }, c =>
        {
            var pattern = c.Values.Pattern("pattern");
            c.Judge(r => r.IsUnreadable || r.IsError || string.IsNullOrWhiteSpace(r.Entry.Body) ? RuleVerdict.NotApplicable : RuleVerdict.Of(!pattern.IsMatch(r.FirstLine)));
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "CTX-013", Category = QualityCategory.Context, Severity = QualitySeverity.Medium, Weight = 2, Limit = 20, Applicability = "Records with a message",
            Title = "Placeholders that were not filled in", Description = "The message contains a placeholder such as {OrderId}, %s or ${name} instead of its value.",
            Impact = "The one value that the message was written for is missing.",
            Recommendation = "Compare the number of placeholders with the number of values. Some libraries need another syntax: {} for SLF4J, %s for Python, {Name} for .NET.",
            Verification = "Share of messages with an open placeholder.", Topic = QualityTopic.StructuredValues,
            Settings = [new("pattern", "Placeholder", DetectorSettingKind.Pattern, @"\{[@$]?[A-Za-z_]\w*(:[^{}""]*)?\}|\{\d*\}|\$\{[\w.]+\}|(^|\s)%[sd](\s|$|[.,:;])", "Text that must not be in a finished message")],
        }, c =>
        {
            var pattern = c.Values.Pattern("pattern");
            c.Judge(r => r.IsUnreadable || string.IsNullOrWhiteSpace(r.Entry.Body) ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.FirstLine.AsSpan().IndexOfAny('{', '%', '$') < 0 || !pattern.IsMatch(r.FirstLine)));
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "CTX-014", Category = QualityCategory.Context, Severity = QualitySeverity.Low, Limit = 30, Applicability = "Records with a message",
            Title = "Values that were not turned into text", Description = "The message contains null, undefined, or the name of a type instead of a value.",
            Impact = "The author expected a value here. It is not visible whether it was missing or only not written.",
            Recommendation = "Write the properties of an object, not the object. Say \"no customer\" when there is none.",
            Verification = "Share of messages that match the pattern.", Topic = QualityTopic.StructuredValues, Related = ["CTX-013"],
            Settings =
            [
                new("pattern", "Value without content", DetectorSettingKind.Pattern,
                    @"(=|:\s?|\s|'|"")(null|undefined|NaN|\(null\)|<nil>|<null>)($|[\s,.;'"")\]])|\[object Object\]|\bSystem\.(Object|Collections\.[\w.`]+|\w+\[\])|\bjava\.[\w.]+@[0-9a-f]{4,}|<[\w.]+ object at 0x[0-9a-f]+>", "Text that stands for a missing value"),
            ],
        }, c =>
        {
            var pattern = c.Values.Pattern("pattern");
            c.Judge(r => r.IsUnreadable || string.IsNullOrWhiteSpace(r.Entry.Body) ? RuleVerdict.NotApplicable : RuleVerdict.Of(!pattern.IsMatch(r.FirstLine)));
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "CTX-015", Category = QualityCategory.Context, Severity = QualitySeverity.Medium, Applicability = "Records with a duration",
            Title = "Durations without a unit", Description = "The duration is a plain number, and its name does not say the unit.",
            Impact = "35 can be milliseconds or seconds. Log Detective does not guess, so the record has no duration in waterfalls and statistics.",
            Recommendation = "Put the unit into the name: duration_ms. The conventions of OpenTelemetry use seconds.",
            Verification = "Share of durations without a unit.", Reference = QualityReference.OpenTelemetryConventions, Topic = QualityTopic.Outcome, Related = ["RDY-004"],
        }, r =>
        {
            foreach (var field in r.Fields)
            {
                if (field.Node.Role == FieldRole.Duration && !field.IsEmpty)
                {
                    return RuleVerdict.Of(field.Kind != FieldKind.Number || !DurationsWithoutUnit.Contains(field.Node.Name), field.Node.Path);
                }
            }

            return RuleVerdict.NotApplicable;
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "CTX-016", Category = QualityCategory.Context, Severity = QualitySeverity.Low, Limit = 30, Applicability = "Records with a message",
            Title = "Messages that are cut off", Description = "A long message ends with an ellipsis or with a note that it was shortened.",
            Impact = "The missing part is lost, and nobody knows how much it was.",
            Recommendation = "Raise the limit, or put long contents into a field that you shorten on purpose and with a note.",
            Verification = "Share of messages that are cut off.", Related = ["CTX-017"], UnavailableReason = "Log Detective shortened these records itself, so it is not known how they end.",
        }, r => r.IsUnreadable || string.IsNullOrWhiteSpace(r.Entry.Body) ? RuleVerdict.NotApplicable : r.Entry.ParseProblem == ParseProblem.SizeLimit ? RuleVerdict.Unknown : RuleVerdict.Of(!IsCut(r.Entry.Body))),

        new QualityRule(new QualityRuleInfo
        {
            Id = "CTX-017", Category = QualityCategory.Context, Severity = QualitySeverity.Low, Limit = 30, Applicability = "Records with a message",
            Title = "Very long messages", Description = "The first line of the message is longer than the setting.",
            Impact = "Nobody reads it, and the important part is hard to find.",
            Recommendation = "Write one sentence and put the rest into fields.",
            Verification = "Share of messages longer than the setting.", Topic = QualityTopic.StructuredValues, Related = ["NOI-007", "CTX-016"],
            Settings = [new("length", "Longest message", DetectorSettingKind.Number, "2000", "Longer messages are reported", 50) { Unit = "characters" }],
        }, c =>
        {
            var limit = c.Values.Count("length");
            c.Judge(r => r.IsUnreadable || string.IsNullOrWhiteSpace(r.Entry.Body) ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.FirstLine.Length <= limit));
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "CTX-018", Category = QualityCategory.Context, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Aggregate, IsHeuristic = true, Limit = 60, Unit = "event IDs", Applicability = "Event IDs",
            Title = "One event ID for different events", Description = "Many different messages share one event ID.",
            Impact = "The ID cannot be used to find or count an event.",
            Recommendation = "Give every kind of event its own ID. The value 0 usually means that none was set.",
            Verification = "Share of event IDs with more message patterns than the setting.", Topic = QualityTopic.Context, Related = ["CTX-007"],
            Settings = [new("patterns", "Most message patterns per event ID", DetectorSettingKind.Number, "3", "Event IDs with more patterns are reported", 1)],
        }, c =>
        {
            var templates = c.Share(() => new TemplateCollector());
            var limit = c.Values.Count("patterns");
            c.Finish(_ =>
            {
                var tally = c.NewTally();
                foreach (var group in templates.Templates.SelectMany(t => t.EventIds.Select(id => (Id: id, Template: t))).GroupBy(p => p.Id).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    var patterns = group.Select(p => p.Template).Distinct().ToList();
                    tally.AddShared(patterns.SelectMany(t => t.Services.Keys).Distinct(StringComparer.OrdinalIgnoreCase), patterns.Count > limit, $"event {group.Key}: {patterns.Count} patterns");
                    foreach (var t in patterns.Count > limit ? patterns.Take(3) : [])
                    {
                        tally.AddEvidence(t.Example.ServiceName, c.EvidenceOf(t.Example, $"event {group.Key}"));
                    }
                }

                return RuleResult.From(tally);
            });
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "CTX-019", Category = QualityCategory.Context, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Aggregate, IsHeuristic = true, Tolerated = 5, Limit = 60, Applicability = "All records with a message pattern, when there are enough",
            Title = "Messages without a stable pattern", Description = "Very many messages have a wording of their own, so they fit no pattern.",
            Impact = "Equal events cannot be counted, and rare messages do not stand out.",
            Recommendation = "Keep the wording of a message constant and pass what differs as values.",
            Verification = "Share of records whose message pattern occurs only once.", Topic = QualityTopic.StructuredValues, Related = ["STR-016"],
        }, c =>
        {
            var templates = c.Share(() => new TemplateCollector());
            c.Finish(_ =>
            {
                var tally = c.NewTally();
                foreach (var t in templates.Templates.Where(_ => templates.Templates.Sum(x => x.Count) >= 10 * c.Profile.MinimumSample))
                {
                    foreach (var (service, count) in t.Services)
                    {
                        tally.Add(service, null, count, t.Count == 1 ? 1 : 0);
                    }

                    if (t.Count == 1)
                    {
                        tally.AddEvidence(t.Example.ServiceName, c.EvidenceOf(t.Example));
                    }
                }

                return RuleResult.From(tally);
            });
        }),
    ];

    /// <summary>Judges whether records have a field that the profile expects. Without this expectation the rule does not apply.</summary>
    internal static void JudgeExpected(QualityRuleContext context, FieldRole role, Func<QualityRecord, bool> isApplicable)
    {
        var expected = context.Profile.ExpectedFields.Where(f => FieldRoles.Find(f.Name) == role).ToList();
        if (expected.Count == 0)
        {
            context.Finish(_ => RuleResult.NotApplicable($"The profile does not expect the field {FieldRoles.NameOf(role)}."));
            return;
        }

        var services = expected.Exists(f => f.Service is null) ? null : expected.Select(f => f.Service!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        context.Judge(r => !isApplicable(r) || services?.Contains(r.Service) == false ? RuleVerdict.NotApplicable : RuleVerdict.Of(r[role] is not null));
    }

    private static QualityRule Expected(string id, FieldRole role, string name, QualitySeverity severity, double weight, Func<QualityRecord, bool>? isApplicable, string impact, string recommendation) => new(new QualityRuleInfo
    {
        Id = id, Category = QualityCategory.Context, Severity = severity, Weight = weight, RequiredFields = [role],
        Applicability = (role is FieldRole.Endpoint or FieldRole.HttpMethod ? "Records about HTTP requests" : role == FieldRole.HttpStatus ? "Records about the end of an HTTP request" : role == FieldRole.Operation ? "Records of an operation" : "Records that could be read") + ". The profile must expect the field",
        Title = name + " is missing", Description = $"The profile expects {FieldRoles.NameOf(role)}, and the record does not have it under any known name.",
        Impact = impact, Recommendation = recommendation, Verification = $"Share of these records without {FieldRoles.NameOf(role)}.", Reference = QualityReference.OpenTelemetryConventions, Topic = QualityTopic.Context,
    }, c => JudgeExpected(c, role, r => !r.IsUnreadable && (isApplicable?.Invoke(r) ?? true)));

    private static bool IsCut(string body)
    {
        const int longEnough = 150;
        var text = body.AsSpan().TrimEnd();
        return text.EndsWith("[truncated]", StringComparison.OrdinalIgnoreCase) || text.EndsWith("(truncated)", StringComparison.OrdinalIgnoreCase) || text.EndsWith("<truncated>", StringComparison.OrdinalIgnoreCase) ||
               (text.Length >= longEnough && !text.Contains('\n') && (text.EndsWith("...") || text.EndsWith("…")));
    }
}
