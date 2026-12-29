using LogDetective.Application.Detection;
using LogDetective.Application.Fields;
using LogDetective.Application.Quality.Collectors;
using LogDetective.Application.Quality.Records;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality.Rules;

/// <summary>Whether programs can read the logs, and whether the same thing always looks the same.</summary>
internal static class StructureRules
{
    /// <summary>Roles that every service should write under one name, because searches across services use them.</summary>
    private static readonly HashSet<FieldRole> SharedRoles =
        [FieldRole.Timestamp, FieldRole.Level, FieldRole.Service, FieldRole.TraceId, FieldRole.SpanId, FieldRole.CorrelationId, FieldRole.RequestId, FieldRole.MessageId, FieldRole.HttpStatus, FieldRole.HttpMethod, FieldRole.Duration];

    public static IReadOnlyList<ILogQualityRule> All { get; } =
    [
        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "STR-001", Category = QualityCategory.Structure, Severity = QualitySeverity.Medium, Weight = 3, Applicability = "Records that could be read",
            Title = "Records without fields", Description = "The record is text only. It contains neither JSON nor columns nor name=value pairs.",
            Impact = "Values can only be searched as text. Grouping by customer, status or duration needs a pattern for every message.",
            Recommendation = "Write JSON, or at least name=value pairs. Logging libraries can do this without a change of the messages. A profile for old applications does not demand it.",
            Verification = "Share of records that consist of text only.", Reference = QualityReference.OpenTelemetryLogs, Topic = QualityTopic.StructuredValues, Related = ["STR-016"],
        }, r => r.IsUnreadable ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.Shape != RecordShape.Text)),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "STR-002", Category = QualityCategory.Structure, Severity = QualitySeverity.High, Weight = 3, Limit = 10, Applicability = "Records in a structured format",
            Title = "Damaged records", Description = "The record is not valid in its own format, for example JSON that ends in the middle.",
            Impact = "The fields of the record are lost. Damaged records are often the last ones before a crash, which are needed most.",
            Recommendation = "Let one logging library write the whole line. Look for output that is written past the library, for lines that are cut by a transport, and for processes that share a file.",
            Verification = "Share of damaged records.", Reference = QualityReference.Rfc8259 with { IsRequirement = true },
        }, r => r.Entry.ParseProblem == ParseProblem.InvalidContent ? RuleVerdict.Bad(KindOfDamage(r.Entry)) : !r.IsUnreadable && r.Shape == RecordShape.Structured ? RuleVerdict.Good : RuleVerdict.NotApplicable),

        QualityRule.ForAll<FieldCollector>(new QualityRuleInfo
        {
            Id = "STR-003", Category = QualityCategory.Structure, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.CrossSource, Weight = 2, Limit = 30, Unit = "fields", Applicability = "All observed fields",
            Title = "One piece of information under several names", Description = "Fields differ only in upper case, underscores or dashes, or different names are used for the same well-known information.",
            Impact = "A search for user_id does not find records with userId. Reports show only a part without a hint that something is missing.",
            Recommendation = "Agree on one name per piece of information. The semantic conventions of OpenTelemetry are a good start. Until the logs are changed, add aliases to the profile.",
            Verification = "Share of fields that have a second name.", Reference = QualityReference.OpenTelemetryConventions, Topic = QualityTopic.StructuredValues, Related = ["STR-004"],
        }, SeveralNames),

        QualityRule.ForAll<FieldCollector>(new QualityRuleInfo
        {
            Id = "STR-004", Category = QualityCategory.Structure, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Aggregate, IsHeuristic = true, Tolerated = 5, Limit = 60, Unit = "fields",
            Applicability = "Fields whose name consists of several words or begins with an upper-case letter",
            Title = "Mixed ways to write field names", Description = "Some names are written like orderId, others like order_id or OrderId.",
            Impact = "Nobody can guess the name of a field, so queries are slow to write and easy to get wrong.",
            Recommendation = "Choose one way and set it in the naming policy of the serializer.",
            Verification = "Share of fields that are not written in the most frequent way.", Related = ["STR-003"],
        }, MixedStyles),

        QualityRule.ForAll<FieldCollector>(new QualityRuleInfo
        {
            Id = "STR-005", Category = QualityCategory.Structure, Severity = QualitySeverity.High, Level = QualityRuleLevel.Aggregate, Weight = 2, Limit = 25, Unit = "fields", Applicability = "All fields with values",
            Title = "Fields with changing types", Description = "The same field contains, for example, a number in some records and a text in others.",
            Impact = "Many log stores reject the record or drop the field. Comparisons and sums become wrong or impossible.",
            Recommendation = "Give the field one type. Use two names when two different things are meant.",
            Verification = "Share of fields with more than one type.", Topic = QualityTopic.StructuredValues, Related = ["STR-007"],
        }, (c, fields) =>
        {
            var tally = c.NewTally();
            foreach (var f in fields.Fields.Where(f => f.Kinds.Sum() > f.Nulls))
            {
                var kinds = KindsOf(f);
                tally.AddShared(f.Services.Keys, kinds.Count > 1, $"{f.Node.Path}: {string.Join(", ", kinds.Select(k => $"{Name(k.Kind)} {k.Share:P0}"))}");
                if (kinds.Count > 1)
                {
                    AddEvidence(c, tally, kinds.Select(k => (f.ExampleOfKind.GetValueOrDefault(k.Kind), $"{f.Node.Path} is {Name(k.Kind)}")));
                }
            }

            return RuleResult.From(tally);
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "STR-006", Category = QualityCategory.Structure, Severity = QualitySeverity.Medium, Weight = 3, Applicability = "Records of services for which the profile lists expected fields",
            Title = "Missing expected fields", Description = "The profile expects a field that the record does not contain. Well-known fields such as the service name have their own rules.",
            Impact = "Searches and reports that rely on the field leave the record out.",
            Recommendation = "Add the field where the record is written, best in one place for the whole operation (a scope or a logging context).",
            Verification = "Share of records in which at least one expected field is missing or empty.", Topic = QualityTopic.Context,
        }, r =>
        {
            List<string>? missing = null;
            var isExpected = false;
            for (var i = 0; i < r.ExpectedFields.Count && !r.IsUnreadable; i++)
            {
                if (r.ExpectedFields[i].Service is { } service && !service.Equals(r.Service, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                isExpected = true;
                if ((r.ExpectedFound & (1UL << i)) == 0)
                {
                    (missing ??= []).Add(r.ExpectedFields[i].Name);
                }
            }

            return !isExpected ? RuleVerdict.NotApplicable : RuleVerdict.Of(missing is null, missing is null ? null : "without " + string.Join(", ", missing));
        }),

        QualityRule.ForAll<FieldCollector>(new QualityRuleInfo
        {
            Id = "STR-007", Category = QualityCategory.Structure, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.Aggregate, Limit = 20, Unit = "values", Applicability = "Values of fields for which the profile states a type",
            Title = "Values of an unexpected type", Description = "The profile states the type of a field, and the logs contain another one.",
            Impact = "What the team agreed on does not hold, so reports that rely on it are wrong.",
            Recommendation = "Correct the type where the field is written, or the expectation in the profile.",
            Verification = "Share of values with another type.", Related = ["STR-005"],
        }, (c, fields) =>
        {
            var tally = c.NewTally();
            foreach (var expected in c.Profile.ExpectedFields.Where(e => e.Type != ExpectedType.Any))
            {
                foreach (var f in fields.Fields.Where(f => Matches(f.Node, expected.Name)))
                {
                    foreach (var (service, counts) in f.Services.Where(s => expected.Service is null || expected.Service.Equals(s.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        var all = counts.Kinds.Sum() - counts.Kinds[(int)FieldKind.Null];
                        tally.Add(service, null, all, all - counts.Kinds[(int)KindOf(expected.Type)], $"{f.Node.Path} should be {Name(KindOf(expected.Type))}");
                    }

                    AddEvidence(c, tally, f.ExampleOfKind.Where(e => e.Key != KindOf(expected.Type)).OrderBy(e => e.Key).Select(e => ((LogEntry?)e.Value, $"{f.Node.Path} is {Name(e.Key)}")));
                }
            }

            return RuleResult.From(tally);
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "STR-008", Category = QualityCategory.Structure, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Aggregate, Tolerated = 5, Limit = 60, Unit = "fields", Applicability = "Fields that occur often enough",
            Title = "Fields that are mostly empty", Description = "The field is written, but its value is usually null or empty.",
            Impact = "Empty fields cost space and hide whether the value is unknown, does not apply or was forgotten.",
            Recommendation = "Leave the field out when there is no value. Check whether the value is set too late.",
            Verification = "Share of fields that are empty more often than the setting.",
            Settings = [new("share", "Tolerated share of empty values", DetectorSettingKind.Number, "50", "Fields that are empty more often are reported") { Maximum = 100, Unit = "%" }],
        }, c =>
        {
            var fields = c.Share(() => new FieldCollector());
            var share = c.Values.Number("share") / 100;
            c.Finish(_ =>
            {
                var tally = c.NewTally();
                foreach (var f in fields.Fields.Where(f => f.Present >= c.Profile.MinimumSample))
                {
                    var empty = (double)(f.Nulls + f.Empty) / f.Kinds.Sum();
                    tally.AddShared(f.Services.Keys, empty > share, $"{f.Node.Path}: {empty:P0} empty");
                }

                return RuleResult.From(tally);
            });
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "STR-009", Category = QualityCategory.Structure, Severity = QualitySeverity.Medium, Limit = 20, Applicability = "Records in JSON",
            Title = "The same name twice in one object", Description = "A JSON object contains a name more than once.",
            Impact = "Readers keep only one of the values, and not all of them the same one. The other value is lost without a message.",
            Recommendation = "Find out which part of the logging adds the field a second time. A scope and a message often use the same name.",
            Verification = "Share of records with a repeated name.", Reference = QualityReference.Rfc8259, Topic = QualityTopic.StructuredValues,
        }, r => !r.IsJson ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.DuplicateField is null, r.DuplicateField is { } f ? $"{f.Path} twice" : null)),

        new QualityRule(new QualityRuleInfo
        {
            Id = "STR-010", Category = QualityCategory.Structure, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Aggregate, IsHeuristic = true, Limit = 60, Unit = "fields", Applicability = "Fields that contain objects",
            Title = "Nested objects without a fixed form", Description = "An object has other members from record to record, and no form is clearly the usual one.",
            Impact = "Nobody can rely on a member of the object, and log stores create a column for each of them.",
            Recommendation = "Write only the members that are needed, under fixed names, instead of whole objects.",
            Verification = "Share of object fields whose most frequent form is rarer than the setting.", Related = ["STR-013"], Topic = QualityTopic.StructuredValues,
            Settings =
            [
                new("share", "Smallest share of the usual form", DetectorSettingKind.Number, "50", "Objects whose most frequent form is rarer are reported") { Maximum = 100, Unit = "%" },
                new("forms", "Smallest number of forms", DetectorSettingKind.Number, "5", "Objects with fewer forms are not reported", 2),
            ],
        }, c =>
        {
            var fields = c.Share(() => new FieldCollector());
            var (share, forms) = (c.Values.Number("share") / 100, c.Values.Count("forms"));
            c.Finish(_ =>
            {
                var tally = c.NewTally();
                foreach (var f in fields.Fields.Where(f => f.Kinds[(int)FieldKind.Object] >= c.Profile.MinimumSample && f.Forms.Count > 0))
                {
                    var usual = (double)f.Forms.Values.Max() / (f.Forms.Values.Sum() + f.OtherForms);
                    tally.AddShared(f.Services.Keys, f.Forms.Count >= forms && usual < share, $"{f.Node.Path}: {f.Forms.Count}{(f.OtherForms > 0 ? " or more" : string.Empty)} forms, the usual one in {usual:P0}");
                }

                return RuleResult.From(tally);
            });
        }),

        QualityRule.ForAll<FieldCollector>(new QualityRuleInfo
        {
            Id = "STR-011", Category = QualityCategory.Structure, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Source, IsHeuristic = true, Limit = 30, Unit = "fields", Applicability = "Fields of services with enough structured records",
            Title = "Fields that appear or disappear", Description = "A field that is usual in one part of the logs does not occur in another part of the same service.",
            Impact = "Queries work for one period and return nothing for another. A new version of the application is a common reason and can be intended.",
            Recommendation = "Keep old names for a while when a field is renamed, and write the version of the application into every record.",
            Verification = "Share of fields that are frequent at one end of the logs and missing at the other.", Related = ["STR-012"],
        }, Changes),

        QualityRule.ForAll<FieldCollector>(new QualityRuleInfo
        {
            Id = "STR-012", Category = QualityCategory.Structure, Severity = QualitySeverity.Low, Level = QualityRuleLevel.CrossSource, IsHeuristic = true, Limit = 30, Unit = "fields", Applicability = "Fields of services that run on several hosts",
            Title = "Instances of a service that write different fields", Description = "A field is usual on one host and missing on another one of the same service.",
            Impact = "The instances probably run with different versions or settings. Results depend on which instance handled a request.",
            Recommendation = "Compare the version and the logging configuration of the hosts.",
            Verification = "Share of fields that are frequent on one host and missing on another.", Related = ["STR-011"],
        }, Instances),

        new QualityRule(new QualityRuleInfo
        {
            Id = "STR-013", Category = QualityCategory.Structure, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.Aggregate, Limit = 50, Unit = "fields", Applicability = "All observed fields",
            Title = "Values used as field names", Description = "An object has a very large number of different members. Their names are probably values, such as customer numbers.",
            Impact = "Log stores create a column for each name until a limit is reached, and then reject new fields.",
            Recommendation = "Write a list of pairs, or a fixed field for the name and one for the value.",
            Verification = "Share of fields that belong to objects with more members than the setting.", Topic = QualityTopic.StructuredValues, Related = ["STR-010"],
            Settings = [new("members", "Largest number of members", DetectorSettingKind.Number, "100", "Objects with more different members are reported", 10)],
        }, c =>
        {
            var fields = c.Share(() => new FieldCollector());
            var limit = c.Values.Count("members");
            c.Finish(_ =>
            {
                var tally = c.NewTally();
                foreach (var group in fields.Fields.GroupBy(f => f.Node.Parent!))
                {
                    var isDynamic = group.Count() > limit;
                    foreach (var f in group)
                    {
                        tally.AddShared(f.Services.Keys, isDynamic, group.Key.Id == 0 ? "the record itself" : group.Key.Path);
                    }

                    if (isDynamic)
                    {
                        AddEvidence(c, tally, group.Take(3).Select(f => (f.Examples.FirstOrDefault(), $"member of {(group.Key.Id == 0 ? "the record" : group.Key.Path)}")));
                    }
                }

                return RuleResult.From(tally);
            });
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "STR-014", Category = QualityCategory.Structure, Severity = QualitySeverity.Medium, Limit = 40, Applicability = "Records that could be read",
            Title = "JSON inside of a text", Description = "A message or a text field contains JSON as text.",
            Impact = "The values inside cannot be searched as fields, and the escaped text is hard to read.",
            Recommendation = "Pass the object to the logging library as a value instead of turning it into text first.",
            Verification = "Share of records with JSON inside of a text.", Topic = QualityTopic.StructuredValues,
        }, r => r.IsUnreadable ? RuleVerdict.NotApplicable
            : r.EmbeddedJson is { } f ? RuleVerdict.Bad($"in {f.Path}")
            : RuleVerdict.Of(r.IsJson || !HasJson(r.FirstLine), "in the message")),

        QualityRule.ForAll<ServiceCollector>(new QualityRuleInfo
        {
            Id = "STR-015", Category = QualityCategory.Structure, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.Source, Limit = 40, Applicability = "Records of services that write structured records",
            Title = "Structured and plain records in one service", Description = "A service writes structured records and, between them, lines of plain text.",
            Impact = "The plain lines are missing in every search that uses fields. They often come from a library, from the start of the process or from a crash.",
            Recommendation = "Redirect the output of libraries and of the runtime to the same logging library.",
            Verification = "Share of records in the less frequent form.", Related = ["STR-001"],
        }, (c, services) =>
        {
            var tally = c.NewTally();
            foreach (var s in services.Services.Where(s => s.Shapes[(int)RecordShape.Structured] > 0 && s.Records >= c.Profile.MinimumSample))
            {
                var structured = s.Shapes[(int)RecordShape.Structured];
                var plain = s.Shapes[(int)RecordShape.Text] + s.Shapes[(int)RecordShape.TextWithValues];
                tally.Add(s.Name, null, structured + plain, Math.Min(structured, plain));
                if (plain > 0)
                {
                    AddEvidence(c, tally, [(s.ShapeExamples[(int)RecordShape.Structured], "structured"), (s.ShapeExamples[(int)RecordShape.Text] ?? s.ShapeExamples[(int)RecordShape.TextWithValues], "plain text")]);
                }
            }

            return RuleResult.From(tally);
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "STR-016", Category = QualityCategory.Structure, Severity = QualitySeverity.Medium, Weight = 3, Applicability = "Structured records whose message contains a number or a quoted value",
            Title = "Values only in the message", Description = "The record is structured, but the values of the message are not available as fields.",
            Impact = "You can read \"Order 4711 completed\", but you cannot ask for all records of order 4711 or count the orders.",
            Recommendation = "Pass values as named parameters of the message instead of putting them into the text.",
            Verification = "Share of such records without a field of their own.", Topic = QualityTopic.StructuredValues, Related = ["STR-001"],
        }, r => r.IsUnreadable || r.Shape != RecordShape.Structured || !HasValue(r.FirstLine) ? RuleVerdict.NotApplicable
            : RuleVerdict.Of(r[FieldRole.Template] is not null || r.Fields.Any(f => !f.IsEmpty && f.Kind != FieldKind.Object && IsOwn(f.Node.Role)))),
    ];

    /// <summary>A field that says something about this event and not about where it was written.</summary>
    private static bool IsOwn(FieldRole role) =>
        role is FieldRole.None or FieldRole.Endpoint or FieldRole.HttpMethod or FieldRole.HttpStatus or FieldRole.Duration or FieldRole.Operation or FieldRole.Payload or FieldRole.Messaging;

    internal static bool HasValue(string message) => message.AsSpan().ContainsAnyInRange('0', '9') || message.Contains('\'') || message.Contains('"');

    private static bool HasJson(string text)
    {
        var start = text.IndexOf("{\"", StringComparison.Ordinal);
        return start >= 0 && text.IndexOf("\":", start, StringComparison.Ordinal) > 0 && text.LastIndexOf('}') > start;
    }

    private static string KindOfDamage(LogEntry entry) =>
        entry.RawRecord?.TrimStart().StartsWith('{') == true ? entry.RawRecord.TrimEnd().EndsWith('}') ? "JSON with an error" : "JSON that is cut off" : "wrong number of columns or another content";

    private static RuleResult SeveralNames(QualityRuleContext c, FieldCollector fields)
    {
        var all = fields.Fields.ToList();
        var affected = new Dictionary<ObservedField, string>();
        foreach (var group in all.GroupBy(f => (f.Node.Parent, Name: FieldNames.Normalize(f.Node.Name).Replace(".", string.Empty, StringComparison.Ordinal))).Where(g => g.Count() > 1))
        {
            Mark(group.ToList());
        }

        foreach (var group in all.Where(f => SharedRoles.Contains(f.Node.Role) && f.Kinds.Sum() > f.Nulls).GroupBy(f => f.Node.Role))
        {
            // Two names in the same service often mean two things. Between services they mean the same.
            var names = group.Where(f => !affected.ContainsKey(f)).ToList();
            if (names.Count > 1 && names.Exists(a => names.Exists(b => a != b && !a.Services.Keys.Any(b.Services.ContainsKey))))
            {
                Mark(names);
            }
        }

        var tally = c.NewTally();
        foreach (var f in all)
        {
            var note = affected.GetValueOrDefault(f);
            tally.AddShared(f.Services.Keys, note is not null, note);
            if (note is not null)
            {
                AddEvidence(c, tally, [(f.Examples.FirstOrDefault() ?? f.ExampleOfKind.Values.FirstOrDefault(), f.Node.Path)]);
            }
        }

        return RuleResult.From(tally);

        void Mark(List<ObservedField> names)
        {
            var note = string.Join(", ", names.OrderByDescending(f => f.Present).ThenBy(f => f.Node.Path, StringComparer.Ordinal).Select(f => f.Node.Path));
            names.ForEach(f => affected[f] = note);
        }
    }

    private static RuleResult MixedStyles(QualityRuleContext c, FieldCollector fields)
    {
        const int minimum = 5;
        var styled = fields.Fields.Where(f => f.Node.Style != NameStyle.Neutral).ToList();
        if (styled.Count < minimum)
        {
            return RuleResult.NotApplicable("There are too few field names with a recognisable way of writing.");
        }

        var usual = styled.GroupBy(f => f.Node.Style).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        var tally = c.NewTally();
        foreach (var f in styled.OrderBy(f => f.Node.Path, StringComparer.Ordinal))
        {
            tally.AddShared(f.Services.Keys, f.Node.Style != usual, StyleName(f.Node.Style));
        }

        var others = string.Join(", ", styled.Where(f => f.Node.Style != usual).Select(f => f.Node.Path).Order(StringComparer.Ordinal).Take(10));
        return RuleResult.From(tally) with { Observation = $"Most names are written as {StyleName(usual)}." + (others.Length > 0 ? $" Different: {others}." : string.Empty) };
    }

    private static RuleResult Changes(QualityRuleContext c, FieldCollector fields)
    {
        const double frequent = 0.5;
        var tally = c.NewTally();
        foreach (var (service, schema) in fields.Schemas.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
        {
            // Eight times the sample: each end is a quarter of the records and must be large enough itself.
            if (schema.Structured < 8 * c.Profile.MinimumSample)
            {
                continue;
            }

            var parts = (int)((schema.Structured - 1) / schema.Along.Width) + 1;
            var quarter = parts / 4;
            var (first, last) = (Sum(schema.Along.Counts, 0, quarter), Sum(schema.Along.Counts, parts - quarter, quarter));
            foreach (var (node, counts) in schema.Fields)
            {
                var along = counts.WithWidth(schema.Along.Width);
                var (atFirst, atLast) = ((double)Sum(along, 0, quarter) / first, (double)Sum(along, parts - quarter, quarter) / last);
                var note = atFirst == 0 && atLast >= frequent ? "appears later" : atLast == 0 && atFirst >= frequent ? "disappears" : null;
                tally.Add(service, null, 1, note is null ? 0 : 1, $"{service}: {node.Path} {note}");
            }
        }

        return tally.Applicable > 0 ? RuleResult.From(tally) : RuleResult.NotApplicable("No service has enough structured records to compare its beginning with its end.");
    }

    private static RuleResult Instances(QualityRuleContext c, FieldCollector fields)
    {
        const double frequent = 0.5;
        var tally = c.NewTally();
        foreach (var (service, schema) in fields.Schemas.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
        {
            var instances = schema.Instances.Where(i => i.Value.Records >= 2 * c.Profile.MinimumSample).OrderBy(i => i.Key, StringComparer.OrdinalIgnoreCase).ToList();
            if (instances.Count < 2)
            {
                continue;
            }

            foreach (var node in instances.SelectMany(i => i.Value.Fields.Keys).Distinct())
            {
                var with = instances.Where(i => (i.Value.Fields.GetValueOrDefault(node)?.Value ?? 0) >= frequent * i.Value.Records).ToList();
                var without = instances.Where(i => !i.Value.Fields.ContainsKey(node)).ToList();
                var differs = with.Count > 0 && without.Count > 0;
                tally.Add(service, null, 1, differs ? 1 : 0, differs ? $"{service}: {node.Path} on {with[0].Key}, not on {without[0].Key}" : null);
            }
        }

        return tally.Applicable > 0 ? RuleResult.From(tally) : RuleResult.NotApplicable("No service has enough structured records from several hosts.");
    }

    private static long Sum(IReadOnlyList<long> counts, int from, int length) => counts.Skip(from).Take(length).Sum();

    private static List<(FieldKind Kind, double Share)> KindsOf(ObservedField f)
    {
        var all = (double)(f.Kinds.Sum() - f.Nulls);
        return Enum.GetValues<FieldKind>().Where(k => k != FieldKind.Null && f.Kinds[(int)k] > 0).Select(k => (k, f.Kinds[(int)k] / all)).OrderByDescending(k => k.Item2).ToList();
    }

    private static bool Matches(FieldNode node, string name) =>
        (node.Role != FieldRole.None && FieldRoles.Find(name) == node.Role) || FieldNames.AreEqual(node.Path, name) || FieldNames.AreEqual(node.Name, name);

    private static void AddEvidence(QualityRuleContext c, RuleTally tally, IEnumerable<(LogEntry? Entry, string Note)> examples)
    {
        foreach (var (entry, note) in examples)
        {
            if (entry is not null && tally.WantsEvidence(entry.ServiceName))
            {
                tally.AddEvidence(entry.ServiceName, c.EvidenceOf(entry, note));
            }
        }
    }

    private static FieldKind KindOf(ExpectedType type) => type switch
    {
        ExpectedType.Number => FieldKind.Number,
        ExpectedType.Boolean => FieldKind.Boolean,
        ExpectedType.Object => FieldKind.Object,
        ExpectedType.List => FieldKind.List,
        _ => FieldKind.Text,
    };

    private static string Name(FieldKind kind) => kind switch
    {
        FieldKind.Boolean => "true/false",
        _ => kind.ToString().ToLowerInvariant(),
    };

    private static string StyleName(NameStyle style) => style switch
    {
        NameStyle.CamelCase => "orderId",
        NameStyle.PascalCase => "OrderId",
        NameStyle.SnakeCase => "order_id",
        NameStyle.KebabCase => "order-id",
        _ => "ORDER_ID",
    };
}
