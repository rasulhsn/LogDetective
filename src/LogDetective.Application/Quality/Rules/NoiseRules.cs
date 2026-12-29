using System.Text;
using LogDetective.Application.Common;
using LogDetective.Application.Detection;
using LogDetective.Application.Quality.Collectors;
using LogDetective.Application.Quality.Records;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality.Rules;

/// <summary>What costs space and attention without helping.</summary>
internal static class NoiseRules
{
    private const int Kilobyte = 1024;

    public static IReadOnlyList<ILogQualityRule> All { get; } =
    [
        new QualityRule(new QualityRuleInfo
        {
            Id = "NOI-001", Category = QualityCategory.Noise, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.Aggregate, Weight = 2, Limit = 30, Applicability = "Records with a time and an original text",
            Title = "Records that exist twice", Description = $"The record is equal to an earlier one of the same source in every character, its time included. The last {VolumeCollector.DuplicateWindow:N0} records are compared.",
            Impact = "Counts, rates and alerts are too high, and the storage is paid twice.",
            Recommendation = "Look for two outputs that write to the same file, for a logger that passes records to its parent as well, and for a collector that reads a file again.",
            Verification = "Share of records that repeat an earlier one exactly.", Topic = QualityTopic.Volume,
            UnavailableReason = "The records have no time or no original text, so a repetition cannot be told from a new event.",
        }, c =>
        {
            var volume = c.Share(() => new VolumeCollector());
            c.JudgeInOrder(r => r.Entry.Timestamp is null || r.Entry.RawRecord is null ? RuleVerdict.Unknown : RuleVerdict.Of(!volume.IsDuplicate));
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "NOI-002", Category = QualityCategory.Noise, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Aggregate, IsHeuristic = true, Weight = 2, Tolerated = 2, Limit = 50, Applicability = "Records with a time",
            Title = "The same message many times in a row", Description = "A service writes the same message pattern again and again, with nothing in between.",
            Impact = "Everything else scrolls out of sight. The hundredth line says no more than the first.",
            Recommendation = "Write a summary with a count, for example \"250 items imported in {Duration}\", or write only every n-th record.",
            Verification = "Share of records in a series beyond the setting.", Topic = QualityTopic.Volume, Related = ["NOI-004"],
            Settings =
            [
                new("records", "Longest series", DetectorSettingKind.Number, "20", "Records of one pattern in a row that are not reported", 2),
                new("pause", "Longest pause in a series", DetectorSettingKind.Duration, "1s", "A longer pause ends the series"),
            ],
        }, c =>
        {
            var (limit, pause) = (c.Values.Count("records"), c.Values.Duration("pause"));
            var series = new Dictionary<string, (MessageTemplate Template, DateTimeOffset Time, int Count)>(StringComparer.OrdinalIgnoreCase);
            c.JudgeInOrder(r =>
            {
                if (r.Entry.Timestamp is not { } time || r.Template is not { } template || (series.Count >= 500 && !series.ContainsKey(r.Service)))
                {
                    return RuleVerdict.NotApplicable;
                }

                var last = series.GetValueOrDefault(r.Service);
                var count = ReferenceEquals(last.Template, template) && time - last.Time <= pause ? last.Count + 1 : 1;
                series[r.Service] = (template, time, count);
                return RuleVerdict.Of(count <= limit, count > limit ? template.Text : null);
            });
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "NOI-003", Category = QualityCategory.Noise, Severity = QualitySeverity.Suggestion, Level = QualityRuleLevel.Aggregate, IsHeuristic = true, Limit = 70, Applicability = "All records with a message pattern",
            Title = "A few messages make up most of the logs", Description = "One message pattern has a very large share of all records.",
            Impact = "The volume is decided by one line of code. Changing it saves more than everything else.",
            Recommendation = "Check who reads this message. Often a metric answers the question better and costs almost nothing.",
            Verification = "Share of records of a pattern beyond the setting.", Topic = QualityTopic.Volume, Related = ["NOI-010"],
            Settings = [new("share", "Largest share of one pattern", DetectorSettingKind.Number, "25", "What a pattern has beyond this share is reported") { Maximum = 100, Unit = "%" }],
        }, c =>
        {
            var templates = c.Share(() => new TemplateCollector());
            var share = c.Values.Number("share") / 100;
            c.Finish(_ =>
            {
                var tally = c.NewTally();
                var total = templates.Templates.Sum(t => t.Count);
                foreach (var t in templates.Templates.Where(_ => templates.Count > 3))
                {
                    var excess = Math.Max(0, t.Count - (long)(share * total));
                    foreach (var (service, count) in t.Services)
                    {
                        tally.Add(service, null, count, excess * count / t.Count, t.Text);
                    }

                    if (excess > 0)
                    {
                        tally.AddEvidence(t.Example.ServiceName, c.EvidenceOf(t.Example));
                    }
                }

                return RuleResult.From(tally);
            });
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "NOI-004", Category = QualityCategory.Noise, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.Aggregate, IsHeuristic = true, Tolerated = 1, Limit = 50, Applicability = "Records with a time and a message pattern",
            Title = "Log storms", Description = "Within one minute a message pattern is written far more often than usual and more often than the setting.",
            Impact = "A storm fills disks and budgets, slows the application down and hides the first error, which started it.",
            Recommendation = "Limit how often one message may be written per minute, and wait longer between attempts of a failing operation.",
            Verification = "Share of records beyond the setting within a minute.", Topic = QualityTopic.Volume, Related = ["NOI-002", "NOI-005"],
            Settings =
            [
                new("records", "Records per minute", DetectorSettingKind.Number, "1000", "More records of one pattern in a minute can be a storm", 10),
                new("factor", "Times the usual rate", DetectorSettingKind.Number, "10", "How much more than in the minutes before", 1),
            ],
        }, c =>
        {
            var (limit, factor) = (c.Values.Count("records"), c.Values.Number("factor"));
            var rates = new Dictionary<MessageTemplate, (long Minute, long InMinute, long Before, long Minutes)>();
            c.JudgeInOrder(r =>
            {
                if (r.Entry.Timestamp is not { } time || r.Template is not { } template)
                {
                    return RuleVerdict.NotApplicable;
                }

                var minute = time.UtcTicks / TimeSpan.TicksPerMinute;
                var rate = rates.GetValueOrDefault(template);
                rate = rate.InMinute > 0 && minute == rate.Minute ? rate with { InMinute = rate.InMinute + 1 }
                    : (minute, 1, rate.Before + rate.InMinute, rate.InMinute > 0 ? rate.Minutes + 1 : 0);
                rates[template] = rate;
                var usual = rate.Minutes == 0 ? 0 : (double)rate.Before / rate.Minutes;
                return RuleVerdict.Of(rate.InMinute <= limit || rate.InMinute <= factor * usual, template.Text);
            });
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "NOI-005", Category = QualityCategory.Noise, Severity = QualitySeverity.Low, IsHeuristic = true, Tolerated = 2, Limit = 40, Applicability = "Records that could be read",
            Title = "Many records about retries", Description = "A noticeable part of the records reports another attempt.",
            Impact = "Every attempt is written, but the reader wants to know whether it worked in the end. Many retries also point to a real problem.",
            Recommendation = "Write the first failure and the final result with the number of attempts. Write single attempts at the level Debug.",
            Verification = "Share of records that match the pattern for retries of the profile.", Topic = QualityTopic.Volume, Related = ["RDY-006"],
        }, r => r.IsUnreadable ? RuleVerdict.NotApplicable : RuleVerdict.Of(!r.SaysRetry)),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "NOI-006", Category = QualityCategory.Noise, Severity = QualitySeverity.Low, IsHeuristic = true, Tolerated = 1, Limit = 40, Applicability = "Records that could be read",
            Title = "Health checks in the logs", Description = "A noticeable part of the records comes from calls that only ask whether the service is alive.",
            Impact = "They repeat every few seconds for ever and say nothing as long as they succeed.",
            Recommendation = "Exclude the addresses of health checks from the logging of requests, and write only failures.",
            Verification = "Share of records that match the pattern for health checks of the profile.", Topic = QualityTopic.Volume,
        }, r => r.IsUnreadable ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.IsError || !r.IsHealthCheck)),

        new QualityRule(new QualityRuleInfo
        {
            Id = "NOI-007", Category = QualityCategory.Noise, Severity = QualitySeverity.Medium, Limit = 20, Applicability = "All records. Large stack traces, contents of requests and long messages have their own rules",
            Title = "Very large records", Description = "The record is larger than the setting.",
            Impact = "Transports and stores cut or reject large records. Reading and searching become slow.",
            Recommendation = "Write the identifier of an object instead of the whole object.",
            Verification = "Share of records larger than the setting.", Topic = QualityTopic.Volume, Related = ["NOI-008", "NOI-009", "CTX-017"],
            Settings = [new("size", "Largest size", DetectorSettingKind.Number, "16", "Larger records are reported", 1) { Unit = "KB" }],
        }, c =>
        {
            var limit = c.Values.Number("size") * Kilobyte;
            c.Judge(r => r.Size > limit && ((r.Entry.StackTrace?.Length ?? 0) > r.Size / 2 || HasPayload(r) || r.FirstLine.Length > r.Size / 2) ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.Size <= limit));
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "NOI-008", Category = QualityCategory.Noise, Severity = QualitySeverity.Medium, IsHeuristic = true, Tolerated = 1, Limit = 50, Applicability = "Records about requests and messages",
            Title = "Contents of requests in the logs", Description = "The record contains the body of a request, an answer or a message.",
            Impact = "Bodies are large and are the most common way for confidential values to get into logs.",
            Recommendation = "Write size, type and the identifiers from the body. Keep whole bodies only for a short examination.",
            Verification = "Share of such records with a body.", Reference = QualityReference.OwaspLogging, Topic = QualityTopic.SensitiveData, Related = ["NOI-007"],
        }, r => HasPayload(r) ? RuleVerdict.Bad($"in {r.Fields.First(f => f.Node.Role == FieldRole.Payload && !f.IsEmpty).Node.Path}") : r.IsHttp || r.IsMessaging ? RuleVerdict.Good : RuleVerdict.NotApplicable),

        new QualityRule(new QualityRuleInfo
        {
            Id = "NOI-009", Category = QualityCategory.Noise, Severity = QualitySeverity.Low, Limit = 50, Applicability = "Records with a stack trace",
            Title = "Very large stack traces", Description = "The stack trace is larger than the setting.",
            Impact = "Large stack traces are cut by transports, and most of their lines belong to frameworks.",
            Recommendation = "Let the logging library shorten frames of frameworks. Keep the frames of your code and all inner exceptions.",
            Verification = "Share of stack traces larger than the setting.", Topic = QualityTopic.Exceptions, Related = ["NOI-007"],
            Settings = [new("size", "Largest size", DetectorSettingKind.Number, "16", "Larger stack traces are reported", 1) { Unit = "KB" }],
        }, c =>
        {
            var limit = c.Values.Number("size") * Kilobyte;
            c.Judge(r => r.Entry.StackTrace is not { Length: > 0 } stack ? RuleVerdict.NotApplicable : RuleVerdict.Of(Encoding.UTF8.GetByteCount(stack) <= limit));
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "NOI-010", Category = QualityCategory.Noise, Severity = QualitySeverity.Suggestion, Level = QualityRuleLevel.Aggregate, IsHeuristic = true, Tolerated = 5, Limit = 70, Applicability = "All records with a message pattern",
            Title = "Frequent messages without information", Description = "A frequent message is always the same: no value in it and no field of its own.",
            Impact = "Thousands of equal lines cost as much as useful ones, and a counter would say the same.",
            Recommendation = "Add the value that differs, or replace the message by a metric.",
            Verification = "Share of records of patterns that never change and are more frequent than the setting.", Topic = QualityTopic.Volume, Related = ["NOI-003"],
            Settings = [new("share", "Share that makes a pattern frequent", DetectorSettingKind.Number, "1", "Rarer patterns are not reported") { Maximum = 100, Unit = "%" }],
        }, c =>
        {
            var templates = c.Share(() => new TemplateCollector());
            var share = c.Values.Number("share") / 100;
            c.Finish(_ =>
            {
                var tally = c.NewTally();
                var total = templates.Templates.Sum(t => t.Count);
                foreach (var t in templates.Templates)
                {
                    var isEmpty = !t.HasValues && t.Count >= c.Profile.MinimumSample && t.Count > share * total && t.WithFields < 0.1 * t.Count;
                    foreach (var (service, count) in t.Services)
                    {
                        tally.Add(service, null, count, isEmpty ? count : 0, t.Text);
                    }

                    if (isEmpty)
                    {
                        tally.AddEvidence(t.Example.ServiceName, c.EvidenceOf(t.Example));
                    }
                }

                return RuleResult.From(tally);
            });
        }),
    ];

    private static bool HasPayload(QualityRecord record)
    {
        foreach (var field in record.Fields)
        {
            if (field.Node.Role == FieldRole.Payload && !field.IsEmpty)
            {
                return true;
            }
        }

        return false;
    }
}
