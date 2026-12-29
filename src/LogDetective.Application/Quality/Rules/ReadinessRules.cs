using System.Text.RegularExpressions;
using LogDetective.Application.Detection;
using LogDetective.Application.Fields;
using LogDetective.Application.Quality.Collectors;
using LogDetective.Application.Quality.Records;
using LogDetective.Application.Sequences;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality.Rules;

/// <summary>
/// Whether the logs would be enough to reconstruct an operation. "Not observed" never means "did not happen". Operations at
/// the edges of the logs do not count, because their missing part may simply not have been loaded.
/// </summary>
internal static partial class ReadinessRules
{
    public static IReadOnlyList<ILogQualityRule> All { get; } =
    [
        new QualityRule(new QualityRuleInfo
        {
            Id = "RDY-001", Category = QualityCategory.Readiness, Severity = QualitySeverity.High, Level = QualityRuleLevel.Transaction, Cost = QualityRuleCost.High, IsHeuristic = true, Weight = 3, Tolerated = 2, Limit = 60, Unit = "operations",
            Applicability = "Operations with a record about their beginning that do not reach the end of the logs",
            Title = "Operations whose end was not observed", Description = "A record says that the operation began. No later record says how it ended.",
            Impact = "It is not visible whether the operation succeeded, failed or still runs. A crash looks the same as forgotten logging.",
            Recommendation = "Write exactly one record at the end of every operation, also when it fails, with the result and the duration.",
            Verification = "Share of such operations without a record that matches the patterns for success or failure of the profile.", Topic = QualityTopic.Outcome, Related = ["RDY-003"],
        }, c => c.Finish(facts => ForOperations(c, facts, o =>
        {
            var start = IndexOf(o, r => r.SaysStart && !HasOutcome(r));
            return o.IsCutAtEnd || start < 0 ? default : (!o.Records.Skip(start + 1).Any(HasOutcome), ServicesOf(o), o.Records[^1]);
        }))),

        new QualityRule(new QualityRuleInfo
        {
            Id = "RDY-002", Category = QualityCategory.Readiness, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Transaction, Cost = QualityRuleCost.High, IsHeuristic = true, Tolerated = 10, Limit = 90, Unit = "operations",
            Applicability = "Operations with a record about their end that do not begin where the logs begin",
            Title = "Operations whose beginning was not observed", Description = "A record says that the operation ended. No earlier record says that it began.",
            Impact = "Waiting time and duration are unknown, unless the last record states them.",
            Recommendation = "Write a record when an operation begins, or write its duration at the end.",
            Verification = "Share of such operations with neither a beginning nor a duration.", Topic = QualityTopic.Outcome, Related = ["RDY-004"],
        }, c => c.Finish(facts => ForOperations(c, facts, o =>
        {
            var end = IndexOf(o, HasOutcome);
            return o.IsCutAtStart || end < 0 ? default : (!o.Records.Take(end + 1).Any(r => r.SaysStart) && !o.Records.Any(StatesDuration), ServicesOf(o), o.Records[end]);
        }))),

        new QualityRule(new QualityRuleInfo
        {
            Id = "RDY-003", Category = QualityCategory.Readiness, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.Transaction, Cost = QualityRuleCost.High, IsHeuristic = true, Weight = 2, Limit = 60, Unit = "operations",
            Applicability = "Operations with an error that do not reach the end of the logs",
            Title = "Errors without a consequence", Description = "The operation contains an error, but no record says whether the operation failed because of it or went on.",
            Impact = "The most important question after an error stays open: what did the customer notice?",
            Recommendation = "Write the result of the operation where it is decided, for example \"Order {OrderId} was rejected\" or \"used the cached price\".",
            Verification = "Share of operations with errors in which no record states a result.", Topic = QualityTopic.Outcome, Related = ["RDY-001"],
        }, c => c.Finish(facts => ForOperations(c, facts, o =>
        {
            var error = IndexOf(o, r => r.IsError);
            return o.IsCutAtEnd || error < 0 ? default : (!o.Records.Skip(error).Any(HasOutcome), ServicesOf(o), o.Records[error]);
        }))),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "RDY-004", Category = QualityCategory.Readiness, Severity = QualitySeverity.Medium, IsHeuristic = true, Weight = 2, Applicability = "Records of an operation that report its end",
            Title = "Ends without a duration", Description = "The record reports that something was completed, but not how long it took.",
            Impact = "Slow operations cannot be found without calculating the time from two records, which needs an identifier and both of them.",
            Recommendation = "Measure the time in the application and write it with the unit in the name of the field.",
            Verification = "Share of these records without a duration.", Topic = QualityTopic.Outcome, Related = ["CTX-015", "RDY-002"],
        }, r => !r.BelongsToOperation || !(r.SaysSuccess || r.HttpStatus is not null) || (r.SaysStart && r.HttpStatus is null && !EndsRegex().IsMatch(r.FirstLine)) ? RuleVerdict.NotApplicable : RuleVerdict.Of(StatesDuration(r))),

        new QualityRule(new QualityRuleInfo
        {
            Id = "RDY-005", Category = QualityCategory.Readiness, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.Transaction, Cost = QualityRuleCost.High, IsHeuristic = true, Weight = 2, Tolerated = 2, Limit = 60, Unit = "operations",
            Applicability = "Operations with an HTTP request that do not reach the end of the logs",
            Title = "Requests without an answer", Description = "The operation contains an HTTP request, but no record with a status.",
            Impact = "It is not visible whether the request was answered.",
            Recommendation = "Write the status when the request ends, also when it was aborted.",
            Verification = "Share of these operations without a status.", Topic = QualityTopic.Outcome, Related = ["RDY-001", "CTX-010"],
        }, c => c.Finish(facts => ForOperations(c, facts, o =>
        {
            var request = IndexOf(o, r => r[FieldRole.HttpMethod] is not null);
            return o.IsCutAtEnd || request < 0 ? default : (!o.Records.Any(r => r.HttpStatus is not null), ServicesOf(o), o.Records[request]);
        }))),

        new QualityRule(new QualityRuleInfo
        {
            Id = "RDY-006", Category = QualityCategory.Readiness, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.Transaction, Cost = QualityRuleCost.High, IsHeuristic = true, Limit = 60, Unit = "operations",
            Applicability = "Operations with a retry that do not reach the end of the logs",
            Title = "Retries without a result", Description = "The last thing that is known about the operation is another attempt.",
            Impact = "It is not visible whether the attempt worked or the operation was given up.",
            Recommendation = "Write the final result with the number of attempts.",
            Verification = "Share of operations with a retry and no result after it.", Topic = QualityTopic.Outcome, Related = ["NOI-005", "RDY-001"],
        }, c => c.Finish(facts => ForOperations(c, facts, o =>
        {
            var last = -1;
            for (var i = 0; i < o.Records.Count; i++)
            {
                last = o.Records[i].SaysRetry ? i : last;
            }

            return o.IsCutAtEnd || last < 0 ? default : (!o.Records.Skip(last + 1).Any(HasOutcome), ServicesOf(o), o.Records[last]);
        }))),

        new QualityRule(new QualityRuleInfo
        {
            Id = "RDY-007", Category = QualityCategory.Readiness, Severity = QualitySeverity.Suggestion, Level = QualityRuleLevel.Aggregate, IsHeuristic = true, Tolerated = 30, Limit = 100, Unit = "identifiers", Applicability = "Identifiers of operations",
            Title = "Operations with a single record", Description = "The identifier of the operation occurs only once.",
            Impact = "There is nothing to follow. The other records may lack the identifier, or the operation writes only one record, which can be intended.",
            Recommendation = "Check whether all records of a request get the identifier. One complete record at the end of a request is a good practice as well.",
            Verification = "Share of identifiers that occur once.", Topic = QualityTopic.Correlation, Related = ["COR-001"],
        }, c =>
        {
            var identifiers = c.Share(() => new IdentifierCollector());
            c.Finish(facts =>
            {
                var tally = c.NewTally();
                var services = identifiers.Services.GroupBy(s => s.Value).ToDictionary(g => 1UL << g.Key, g => g.First().Key);
                foreach (var use in identifiers.Uses.Values)
                {
                    tally.AddShared(services.TryGetValue(use.Services, out var service) ? [service] : services.Where(s => (s.Key & use.Services) != 0).Select(s => s.Value), use.Count == 1, "one record");
                }

                // The collector counts identifiers without keeping records, so the examples come from the operations.
                foreach (var example in facts.Operations.Operations.Where(o => o.Records.Count == 1).Select(o => o.Records[0]).Where(r => tally.WantsEvidence(r.Service)))
                {
                    tally.AddEvidence(example.Service, c.EvidenceOf(example.Entry, "the only record of its operation"));
                }

                return RuleResult.From(tally) with { IsEstimated = identifiers.IsLimited };
            });
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "RDY-008", Category = QualityCategory.Readiness, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Source, IsHeuristic = true, Unit = "services", Applicability = "Services with enough records with a time",
            Title = "Gaps in the logs", Description = "A service writes regularly and then nothing at all for a long time.",
            Impact = "It is not visible whether nothing happened or records were lost. A stopped service, a lost file or a full disk look the same.",
            Recommendation = "Compare the period with deployments and with the rotation of the files. A regular record that says \"alive\" makes gaps clear.",
            Verification = "Share of services with a pause that is longer than both settings.",
            Settings =
            [
                new("pause", "Shortest gap", DetectorSettingKind.Duration, "10m", "Shorter pauses are not reported"),
                new("factor", "Times the usual pause", DetectorSettingKind.Number, "20", "Compared with the pause that 99 % of the records do not exceed", 2),
            ],
        }, c =>
        {
            var services = c.Share(() => new ServiceCollector());
            var (shortest, factor) = (c.Values.Duration("pause"), c.Values.Number("factor"));
            c.Finish(_ =>
            {
                var tally = c.NewTally();
                foreach (var s in services.Services.Where(s => s.Pauses.Count >= 5 * c.Profile.MinimumSample))
                {
                    var usual = TimeSpan.FromMilliseconds(Math.Max(1, s.Pauses.Percentile(0.99)));
                    var isGap = s.LongestPause >= shortest && s.LongestPause > usual * factor;
                    tally.Add(s.Name, null, 1, isGap ? 1 : 0, isGap ? $"{s.Name}: {DurationText.Humanize(s.LongestPause)}, usually below {DurationText.Humanize(usual)}" : null);
                    if (isGap && s.BeforePause is { } entry)
                    {
                        tally.AddEvidence(s.Name, c.EvidenceOf(entry, "last record before the gap"));
                    }
                }

                return RuleResult.From(tally);
            });
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "RDY-009", Category = QualityCategory.Readiness, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.Transaction, Cost = QualityRuleCost.High, Weight = 2, Limit = 60, Unit = "sequences",
            Applicability = "Sequences of the patterns that are saved in the workspace",
            Title = "Expected steps that were not observed", Description = "A saved pattern describes the steps of a process, and one of them was not found in time.",
            Impact = "Either the step did not happen, or it is not logged. The logs alone cannot tell.",
            Recommendation = "Open the pattern to see where the sequences stop. If the step did happen, let it write a record.",
            Verification = "Share of sequences that are neither complete nor still open.", Topic = QualityTopic.Outcome,
        }, c => c.Finish(facts =>
        {
            if (facts.Operations.Problem is { } problem)
            {
                return RuleResult.NotApplicable(problem);
            }

            if (facts.Operations.Patterns.Count == 0)
            {
                return RuleResult.NotApplicable("The workspace has no saved patterns.");
            }

            var tally = c.NewTally();
            foreach (var pattern in facts.Operations.Patterns)
            {
                foreach (var match in pattern.Matches.Where(m => m.Outcome != SequenceOutcome.Open))
                {
                    var entries = match.Steps.SelectMany(s => s.Events).Select(e => e.Entry).ToList();
                    var isBad = match.Outcome is SequenceOutcome.Incomplete or SequenceOutcome.Timeout or SequenceOutcome.Violated;
                    tally.AddShared(entries.Select(DetectionInput.ServiceOf).Distinct(StringComparer.OrdinalIgnoreCase), isBad, $"{pattern.Pattern.Name}: {match.BrokenTransition ?? match.Outcome.ToString()}");
                    if (isBad && entries.Count > 0)
                    {
                        tally.AddEvidence(entries[^1].ServiceName, c.EvidenceOf(entries[^1], $"last observed step of {pattern.Pattern.Name}"));
                    }
                }
            }

            return tally.Applicable > 0 ? RuleResult.From(tally) with { IsEstimated = facts.Operations.IsSample }
                : facts.Operations.Patterns.Select(p => p.Problem).FirstOrDefault(p => p is not null) is { } error ? RuleResult.Unavailable("A pattern could not be applied: " + error)
                : RuleResult.NotApplicable("The saved patterns do not occur in these logs.");
        })),
    ];

    /// <param name="judge">Null when the rule is not about the operation; otherwise whether it is affected, a note, and the record that shows it.</param>
    internal static RuleResult ForOperations(QualityRuleContext c, QualityFacts facts, Func<ObservedOperation, (bool? IsAffected, string? Note, QualityRecord? Example)> judge)
    {
        if (facts.Operations.Problem is { } problem)
        {
            return RuleResult.Unavailable(problem);
        }

        var tally = c.NewTally();
        foreach (var operation in facts.Operations.Operations.Where(o => o.Records.Count > 1))
        {
            var (isAffected, note, example) = judge(operation);
            if (isAffected is not { } value)
            {
                continue;
            }

            tally.AddShared(operation.Records.Select(r => r.Service).Distinct(StringComparer.OrdinalIgnoreCase), value, note);
            if (value && example is not null && tally.WantsEvidence(example.Service))
            {
                tally.AddEvidence(example.Service, c.EvidenceOf(example.Entry, operation.Transaction.Identifiers.Count > 0 ? "part of " + operation.Transaction.Identifiers[0] : null));
            }
        }

        return tally.Applicable > 0 ? RuleResult.From(tally) with { IsEstimated = facts.Operations.IsSample } : RuleResult.NotApplicable("No complete operation of this kind was observed.");
    }

    private static bool HasOutcome(QualityRecord record) => record.SaysSuccess || record.SaysFailure || record.HttpStatus is not null;

    private static bool StatesDuration(QualityRecord record) => record[FieldRole.Duration] is not null || DurationRegex().IsMatch(record.FirstLine);

    private static int IndexOf(ObservedOperation operation, Func<QualityRecord, bool> match)
    {
        for (var i = 0; i < operation.Records.Count; i++)
        {
            if (match(operation.Records[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static string ServicesOf(ObservedOperation operation) => string.Join(", ", operation.Services.Take(4));

    [GeneratedRegex(@"\b\d+(?:[.,]\d+)?\s?(?:ns|us|µs|ms|s|sec|secs|seconds?|milliseconds?|min|minutes?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"\b(?:completed|finished|succeeded|done|responded)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndsRegex();
}
