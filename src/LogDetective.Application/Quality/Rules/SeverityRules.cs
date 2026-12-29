using LogDetective.Application.Detection;
using LogDetective.Application.Quality.Collectors;
using LogDetective.Application.Quality.Records;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality.Rules;

/// <summary>Whether levels can be used to filter. What the right level is depends on the application, so most rules only suggest a review.</summary>
internal static class SeverityRules
{
    public static IReadOnlyList<ILogQualityRule> All { get; } =
    [
        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "SEV-001", Category = QualityCategory.Severity, Severity = QualitySeverity.Medium, Weight = 3, Applicability = "Records that could be read",
            Title = "Records without a level", Description = "The record has no level.",
            Impact = "Errors cannot be filtered or counted. An alert on errors does not see the record.",
            Recommendation = "Let the logging library write the level with every record.",
            Verification = "Share of records without a level.", Reference = QualityReference.OpenTelemetryLogs, Topic = QualityTopic.Levels, Related = ["SEV-002"],
        }, r => r.IsUnreadable || (r.Entry.SeverityText is not null && r.Level == LogSeverity.Unknown) ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.Level != LogSeverity.Unknown)),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "SEV-002", Category = QualityCategory.Severity, Severity = QualitySeverity.Medium, Weight = 2, Limit = 30, Applicability = "Records with a level",
            Title = "Unknown levels", Description = "The level is a word or a number whose meaning is not known.",
            Impact = "The record is left out by every filter for a level.",
            Recommendation = "Use the usual names. If your system has its own, enter their meaning in the profile.",
            Verification = "Share of records with an unknown level.", Reference = QualityReference.OpenTelemetryLogs, Topic = QualityTopic.Levels, Related = ["SEV-001"],
        }, r => r.IsUnreadable || r.Entry.SeverityText is not { } text ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.Level != LogSeverity.Unknown, text.Length <= 20 ? $"'{text}'" : null)),

        QualityRule.ForAll<ServiceCollector>(new QualityRuleInfo
        {
            Id = "SEV-003", Category = QualityCategory.Severity, Severity = QualitySeverity.Low, Level = QualityRuleLevel.CrossSource, Limit = 80, Applicability = "Records with a known level",
            Title = "Different names for one level", Description = "The same level is written in several ways, for example WARN, Warning and wrn.",
            Impact = "A search for one spelling misses the others. Log Detective knows the usual ones, other tools may not.",
            Recommendation = "Set one spelling in the output format of all services.",
            Verification = "Share of records that do not use the most frequent spelling of their level.", Reference = QualityReference.OpenTelemetryLogs, Topic = QualityTopic.Levels,
        }, (c, services) =>
        {
            var spellings = services.Services.SelectMany(s => s.LevelTexts.Select(l => (Service: s, l.Key.Level, l.Key.Text, Records: l.Value))).Where(l => l.Level != LogSeverity.Unknown).ToList();
            var usual = spellings.GroupBy(l => l.Level).ToDictionary(g => g.Key, g => g.GroupBy(l => l.Text).OrderByDescending(t => t.Sum(l => l.Records)).ThenBy(t => t.Key, StringComparer.Ordinal).First().Key);
            var tally = c.NewTally();
            foreach (var (service, level, text, records) in spellings)
            {
                var isOther = usual[level] != text;
                tally.Add(service.Name, null, records, isOther ? records : 0, $"'{text}' instead of '{usual[level]}'");
                if (isOther && service.LevelExamples.TryGetValue((level, text), out var example))
                {
                    tally.AddEvidence(service.Name, c.EvidenceOf(example, $"'{text}'"));
                }
            }

            return RuleResult.From(tally);
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "SEV-004", Category = QualityCategory.Severity, Severity = QualitySeverity.Suggestion, IsHeuristic = true, Tolerated = 5, Limit = 70, Applicability = "Records with a level",
            Title = "Many debug and trace records", Description = "A large part of the records has the level Debug or Trace.",
            Impact = "In production they cost storage and hide what matters. Debug records also contain confidential values more often.",
            Recommendation = "Set the lowest level to Information in production and lower it only for the part that you examine.",
            Verification = "Share of records at the levels Debug and Trace.", Topic = QualityTopic.Levels,
        }, r => r.Level == LogSeverity.Unknown ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.Level is not (LogSeverity.Debug or LogSeverity.Trace))),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "SEV-005", Category = QualityCategory.Severity, Severity = QualitySeverity.Suggestion, IsHeuristic = true, Tolerated = 10, Limit = 70, Applicability = "Records with a level",
            Title = "Very many errors", Description = "A large part of the records has the level Error or Critical.",
            Impact = "When everything is an error, nobody looks at errors any more. It can also be a real incident: then this finding says nothing about the logs.",
            Recommendation = "Use Error for what somebody has to act on. An expected refusal, such as a wrong password, is a warning or information.",
            Verification = "Share of records at the levels Error and Critical.", Topic = QualityTopic.Levels,
        }, r => r.Level == LogSeverity.Unknown ? RuleVerdict.NotApplicable : RuleVerdict.Of(!r.IsError)),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "SEV-006", Category = QualityCategory.Severity, Severity = QualitySeverity.Low, IsHeuristic = true, Weight = 2, Applicability = "Records with an exception and a level",
            Title = "Exceptions at a low level", Description = "The record contains an exception, but its level is Information or lower.",
            Impact = "Nobody who filters for errors or warnings sees the exception. If it was expected and handled, that is right.",
            Recommendation = "Review these places. Use at least Warning when the exception changed the result of an operation.",
            Verification = "Share of exceptions below the level Warning.", Topic = QualityTopic.Levels,
        }, r => !r.Entry.HasException || r.Level == LogSeverity.Unknown ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.Level >= LogSeverity.Warning, r.Level.ToString())),

        new QualityRule(new QualityRuleInfo
        {
            Id = "SEV-007", Category = QualityCategory.Severity, Severity = QualitySeverity.Suggestion, Level = QualityRuleLevel.Aggregate, IsHeuristic = true, Tolerated = 2, Limit = 50, Unit = "message patterns",
            Applicability = "Message patterns that occur often enough",
            Title = "One message at different levels", Description = "Records with the same message pattern have different levels.",
            Impact = "The level does not say how important the message is. Two places in the code probably judge the same event differently.",
            Recommendation = "Compare the places that write the message and agree on one level. A level that depends on the result can be intended.",
            Verification = "Share of message patterns with more than one level.", Topic = QualityTopic.Levels,
        }, c =>
        {
            var templates = c.Share(() => new TemplateCollector());
            c.Finish(_ =>
            {
                var tally = c.NewTally();
                foreach (var t in templates.Templates.Where(t => t.Count >= 5))
                {
                    var levels = Enumerable.Range(1, t.Levels.Length - 1).Where(i => t.Levels[i] > 0).ToList();
                    if (levels.Count > 0)
                    {
                        tally.AddShared(t.Services.Keys, levels.Count > 1, $"{t.Text}: {string.Join(", ", levels.Select(i => $"{(LogSeverity)i} {t.Levels[i]:N0}"))}");
                        if (levels.Count > 1)
                        {
                            tally.AddEvidence(t.Example.ServiceName, c.EvidenceOf(t.Example));
                        }
                    }
                }

                return RuleResult.From(tally);
            });
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "SEV-008", Category = QualityCategory.Severity, Severity = QualitySeverity.Suggestion, Level = QualityRuleLevel.Source, IsHeuristic = true, Unit = "services", Applicability = "Services with enough records with a level",
            Title = "Share of errors changes strongly", Description = "The share of errors in the first half of the logs differs clearly from the second half.",
            Impact = "Something changed: the application, its settings or its surroundings. Scores of the two halves are not comparable.",
            Recommendation = "Look at the time of the change. A new version or another lowest level are common reasons.",
            Verification = "Share of services with a change larger than both settings.", Topic = QualityTopic.Levels,
            Settings =
            [
                new("points", "Smallest difference", DetectorSettingKind.Number, "5", "Difference of the two shares") { Maximum = 100, Unit = "percentage points" },
                new("factor", "Smallest factor", DetectorSettingKind.Number, "3", "How many times larger the one share must be", 1),
            ],
        }, c =>
        {
            var services = c.Share(() => new ServiceCollector());
            var (points, factor) = (c.Values.Number("points") / 100, c.Values.Number("factor"));
            c.Finish(_ =>
            {
                var tally = c.NewTally();
                foreach (var s in services.Services.Where(s => s.Records >= 10 * c.Profile.MinimumSample && s.Levels[0] < s.Records))
                {
                    var half = (int)((s.Records - 1) / s.Along.Width / 2) + 1;
                    var errors = s.Errors.WithWidth(s.Along.Width);
                    var (first, second) = (Share(0), Share(half));
                    var isChange = Math.Abs(first - second) >= points && Math.Max(first, second) >= factor * Math.Min(first, second);
                    tally.Add(s.Name, null, 1, isChange ? 1 : 0, $"{s.Name}: errors from {first:P0} to {second:P0}");

                    double Share(int from) => s.Along.Counts.Skip(from).Take(half).Sum() is > 0 and var all ? (double)errors.Skip(from).Take(half).Sum() / all : 0;
                }

                return RuleResult.From(tally);
            });
        }),
    ];
}
