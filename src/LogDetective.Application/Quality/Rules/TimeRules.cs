using System.Globalization;
using LogDetective.Application.Clocks;
using LogDetective.Application.Detection;
using LogDetective.Application.Fields;
using LogDetective.Application.Quality.Collectors;
using LogDetective.Application.Quality.Records;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality.Rules;

/// <summary>Whether the time of a record can be trusted and compared.</summary>
internal static class TimeRules
{
    private const string Readable = "Records that could be read";

    public static IReadOnlyList<ILogQualityRule> All { get; } =
    [
        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "TIME-001", Category = QualityCategory.Time, Severity = QualitySeverity.High, Weight = 3, Limit = 50, Applicability = Readable,
            Title = "Records without a time", Description = "The record contains no time at all.",
            Impact = "Without a time a record cannot be put in order with others, so it appears in no timeline and no period that you search.",
            Recommendation = "Let the logging library write a time with every record. Configure it once in the output format instead of in the messages.",
            Verification = "Share of records without a time.", Reference = QualityReference.OpenTelemetryLogs, Topic = QualityTopic.Time, Related = ["TIME-002"],
        }, r => r.IsUnreadable || r.Entry.ParseProblem == ParseProblem.UnreadTime || (r.Entry.Timestamp is null && r.Time.Text is not null) ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.Entry.Timestamp is not null)),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "TIME-002", Category = QualityCategory.Time, Severity = QualitySeverity.High, Weight = 2, Limit = 30, Applicability = "Records that contain a time",
            Title = "Times that cannot be read", Description = "The record contains something that looks like a time, but it was not recognised as one.",
            Impact = "The record is treated as if it had no time. Other tools that read the logs will have the same difficulty with an unusual format.",
            Recommendation = "Write times in the format of RFC 3339, for example 2026-03-01T12:30:15.250Z. If you cannot change the format, describe it in a parser profile: then this is only a limit of the reader.",
            Verification = "Share of records with a time that was not recognised.", Reference = QualityReference.Rfc3339, Topic = QualityTopic.Time, Related = ["TIME-001", "TIME-006"],
        }, r => r.IsUnreadable ? RuleVerdict.NotApplicable
            : r.Entry.Timestamp is not null ? RuleVerdict.Good
            : r.Time.Text is not null || r.Entry.ParseProblem == ParseProblem.UnreadTime ? RuleVerdict.Bad(r.Time.Format is { } f ? $"written as {f}" : null) : RuleVerdict.NotApplicable),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "TIME-003", Category = QualityCategory.Time, Severity = QualitySeverity.Medium, Weight = 2, Applicability = "Records with a time as text",
            Title = "Times without a time zone", Description = "The time says neither UTC nor an offset.",
            Impact = "The reader has to guess the zone. A wrong guess moves the records by hours, and in autumn one hour exists twice.",
            Recommendation = "Write times in UTC with a Z at the end, or with their offset.",
            Verification = "Share of times without a zone.", Reference = QualityReference.Rfc3339 with { IsRequirement = true }, Topic = QualityTopic.Time, Related = ["TIME-004"],
            UnavailableReason = "The source does not deliver the original text, so it is not known how the time was written.",
        }, r => r.Entry.Timestamp is null || r.IsUnreadable ? RuleVerdict.NotApplicable : r.Time.Text is null ? RuleVerdict.Unknown : RuleVerdict.Of(r.Time.HasZone != false)),

        QualityRule.ForAll<ServiceCollector>(new QualityRuleInfo
        {
            Id = "TIME-004", Category = QualityCategory.Time, Severity = QualitySeverity.High, Level = QualityRuleLevel.Source, Limit = 20, Applicability = "Records of services that write times as text",
            Title = "Times with and without a time zone in one service", Description = "Some records of a service state the zone of their time and others do not.",
            Impact = "Two records of the same moment can appear hours apart, although they come from the same service.",
            Recommendation = "Use the same output format for all destinations and libraries of the service.",
            Verification = "Share of records in the less frequent form.", Topic = QualityTopic.Time, Related = ["TIME-003"],
        }, (c, services) => Minority(c, services, s => s.WithZone + s.WithoutZone, s => Math.Min(s.WithZone, s.WithoutZone), s => ByZone(s))),

        QualityRule.ForAll<ServiceCollector>(new QualityRuleInfo
        {
            Id = "TIME-005", Category = QualityCategory.Time, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Source, Limit = 50, Applicability = "Records of services that write times as text",
            Title = "Different time formats in one service", Description = "A service writes its times in more than one format. Different zones are counted by another rule.",
            Impact = "Every reader needs a rule for each format, and a format that nobody expected is lost without a message.",
            Recommendation = "Agree on one format, best that of RFC 3339, and set it in one place.",
            Verification = "Share of records that do not use the most frequent format of their service.", Reference = QualityReference.Rfc3339, Topic = QualityTopic.Time, Related = ["TIME-004"],
        }, (c, services) => Minority(c, services, s => s.TimeFormats.Values.Sum(), s => Formats(s).Skip(1).Sum(f => f.Count), s => Formats(s).Skip(1).Select(f => (f.Format, f.Example)))),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "TIME-006", Category = QualityCategory.Time, Severity = QualitySeverity.High, Weight = 2, Limit = 20, Applicability = "Records with a time as text",
            Title = "Ambiguous dates", Description = "Day and month are both numbers up to 12, so the date can be read in two ways: 03/04 is in March or in April.",
            Impact = "The date may already have been read the wrong way round. Nothing in the record shows it.",
            Recommendation = "Write the year first: 2026-04-03. Until then, state the format in a parser profile.",
            Verification = "Share of dates that can be read in two ways.", Reference = QualityReference.Rfc3339, Topic = QualityTopic.Time, Related = ["TIME-002"],
            UnavailableReason = "The source does not deliver the original text, so it is not known how the date was written.",
        }, r => r.IsUnreadable || r.Entry.Timestamp is null ? RuleVerdict.NotApplicable : r.Time.Text is null ? RuleVerdict.Unknown : RuleVerdict.Of(!r.Time.IsAmbiguous, $"written as {r.Time.Format}")),

        new QualityRule(new QualityRuleInfo
        {
            Id = "TIME-007", Category = QualityCategory.Time, Severity = QualitySeverity.Medium, Level = QualityRuleLevel.Source, Applicability = "Records with a time, of services with enough records",
            Title = "Times that are not precise enough", Description = "No record of the service has a finer time than, for example, whole seconds.",
            Impact = "Records of the same second have no order. Durations and causes within a request cannot be seen.",
            Recommendation = "Write at least milliseconds.",
            Verification = "Share of records from services whose times are coarser than the setting.", Topic = QualityTopic.Time,
            Settings = [new("unit", "Required precision", DetectorSettingKind.Duration, "1ms", "Services whose finest unit is larger are reported")],
        }, c =>
        {
            var services = c.Share(() => new ServiceCollector());
            var required = c.Values.Duration("unit").Ticks;
            c.Finish(_ =>
            {
                var tally = c.NewTally();
                foreach (var s in services.Services.Where(s => s.Dated >= c.Profile.MinimumSample))
                {
                    var isCoarse = s.Precision > required;
                    tally.Add(s.Name, null, s.Dated, isCoarse ? s.Dated : 0, $"{s.Name}: {QualityAnalysisBuilder.UnitName(s.Precision)}");
                    if (isCoarse && s.LastEntry is { } example)
                    {
                        tally.AddEvidence(s.Name, c.EvidenceOf(example));
                    }
                }

                return RuleResult.From(tally);
            });
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "TIME-008", Category = QualityCategory.Time, Severity = QualitySeverity.High, Limit = 10, Applicability = "Records with a time",
            Title = "Implausible times", Description = "The time is in the future, or longer ago than the software can be.",
            Impact = "Such records are outside of every period that you search. They often come from a clock that was never set or from a wrong unit.",
            Recommendation = "Check the clock of the host and the unit of numeric times: seconds, milliseconds or nanoseconds since 1970.",
            Verification = "Share of times outside of the plausible period.", Topic = QualityTopic.Time, Related = ["TIME-011"],
            Settings =
            [
                new("future", "Tolerated future", DetectorSettingKind.Duration, "10m", "Later than the time of reading by more than this"),
                new("years", "Oldest plausible age", DetectorSettingKind.Number, "20", "Older times are reported", 1) { Unit = "years" },
            ],
        }, c =>
        {
            var future = c.Values.Duration("future");
            var age = TimeSpan.FromDays(365.25 * c.Values.Number("years"));
            c.Judge(r => (r.Entry.Timestamp, r.Entry.ObservedTimestamp) switch
            {
                (null, _) => RuleVerdict.NotApplicable,
                (_, null) => RuleVerdict.Unknown,
                var (time, seen) when time > seen + future => RuleVerdict.Bad("in the future"),
                var (time, seen) when time < seen - age => RuleVerdict.Bad("too long ago"),
                _ => RuleVerdict.Good,
            });
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "TIME-009", Category = QualityCategory.Time, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Aggregate, IsHeuristic = true, Tolerated = 5, Limit = 60,
            Applicability = "Records of services that write fractions of a second",
            Title = "Many records with exactly the same time", Description = "A long series of records in a row has the same time, although the service writes fractions of a second.",
            Impact = "The time may be that of writing a whole batch and not that of the events. Order and durations inside of the batch are then wrong.",
            Recommendation = "Set the time when the event happens, not when a buffer is written.",
            Verification = "Share of records in series that are longer than the setting.", Topic = QualityTopic.Time, Related = ["TIME-007"],
            Settings = [new("records", "Longest series", DetectorSettingKind.Number, "50", "More records in a row with the same time are reported", 2)],
        }, c =>
        {
            var services = c.Share(() => new ServiceCollector());
            var limit = c.Values.Count("records");
            var series = new Dictionary<string, (long Ticks, int Count)>(StringComparer.OrdinalIgnoreCase);
            c.JudgeInOrder(r =>
            {
                if (r.Entry.Timestamp is not { } time || services.Current is not { Precision: < TimeSpan.TicksPerSecond } service)
                {
                    return RuleVerdict.NotApplicable;
                }

                var last = series.GetValueOrDefault(service.Name);
                var count = last.Ticks == time.UtcTicks ? last.Count + 1 : 1;
                series[service.Name] = (time.UtcTicks, count);
                return RuleVerdict.Of(count <= limit);
            });
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "TIME-010", Category = QualityCategory.Time, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Source, IsHeuristic = true, Tolerated = 1, Limit = 30,
            Applicability = "Records with a time from files, where the order of writing is known",
            Title = "Records out of order", Description = "A record is older than one that stands before it in the same file.",
            Impact = "Reading the file from top to bottom gives a wrong picture. Several threads or processes that write to one file are the usual reason.",
            Recommendation = "Let one process write each file, or use a sequence number. A sudden jump back can also be a changed clock; look at the clock analysis.",
            Verification = "Share of records that are older than an earlier one by more than the tolerance.", Related = ["TIME-011"],
            Settings = [new("tolerance", "Tolerance", DetectorSettingKind.Duration, "1s", "Smaller steps back are normal when several threads write")],
            UnavailableReason = "The sources do not tell in which order the records were written.",
        }, c =>
        {
            const int maxFiles = 2_000;
            var tolerance = c.Values.Duration("tolerance");
            var files = new Dictionary<(string, string), DateTimeOffset>();
            c.JudgeInOrder(r =>
            {
                if (r.Entry.Timestamp is not { } time)
                {
                    return RuleVerdict.NotApplicable;
                }

                if (r.Entry.OriginalRecordId is not { } id || id.LastIndexOf(':') is not (> 0 and var colon) || !long.TryParse(id.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out _))
                {
                    return RuleVerdict.Unknown;
                }

                var file = (r.Entry.SourceId, r.Entry.Resource.GetValueOrDefault("log.file.path") as string ?? id[..colon]);
                if (!files.TryGetValue(file, out var latest))
                {
                    if (files.Count >= maxFiles)
                    {
                        return RuleVerdict.Unknown;
                    }

                    files[file] = time;
                    return RuleVerdict.Good;
                }

                files[file] = time > latest ? time : latest;
                return RuleVerdict.Of(latest - time <= tolerance);
            });
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "TIME-011", Category = QualityCategory.Time, Severity = QualitySeverity.High, Level = QualityRuleLevel.CrossSource, Cost = QualityRuleCost.High, IsHeuristic = true, Weight = 2, Limit = 50, Unit = "services",
            Applicability = "Services whose clocks can be compared through shared requests or messages",
            Title = "Clocks that do not agree", Description = "The records of shared operations are only possible when the clock of one service is ahead of the other.",
            Impact = "An effect can appear before its cause. Durations between services are wrong by the difference.",
            Recommendation = "Synchronize the clocks of the hosts (NTP or PTP). For logs that exist already, set a correction in the clock analysis; the original times are kept.",
            Verification = "Share of comparable services with a proven difference above the setting.", Related = ["TIME-008", "TIME-010"],
            Settings = [new("offset", "Smallest difference", DetectorSettingKind.Duration, "100ms", "Smaller differences are not reported")],
        }, c =>
        {
            var smallest = c.Values.Duration("offset");
            c.Finish(facts =>
            {
                if (facts.Operations.Problem is { } problem)
                {
                    return RuleResult.Unavailable(problem);
                }

                var clocks = facts.Operations.Clocks;
                if (clocks.Clocks.Count < 2)
                {
                    return RuleResult.NotApplicable("There is only one clock.");
                }

                var comparable = clocks.Clocks.Where(k => k.Evidence >= ClockEvidence.Moderate).ToList();
                if (comparable.Count == 0)
                {
                    return RuleResult.Unavailable("The records do not show often enough which service called which, so the clocks cannot be compared.");
                }

                var tally = c.NewTally();
                foreach (var clock in comparable)
                {
                    var isOff = clock.IsOffsetCertain && (clock.Estimate?.Duration() ?? TimeSpan.Zero) >= smallest;
                    tally.Add(clock.Origin, null, 1, isOff ? 1 : 0, clock.Estimate is { } offset ? $"{clock.Origin}: {DurationText.HumanizeSigned(offset)} against {clock.Reference}" : null);
                    if (isOff)
                    {
                        foreach (var entry in clocks.Findings.Where(f => f.Origin == clock.Origin).SelectMany(f => f.Records).Take(3))
                        {
                            tally.AddEvidence(clock.Origin, c.EvidenceOf(entry));
                        }
                    }
                }

                return RuleResult.From(tally) with { IsEstimated = facts.Operations.IsSample, Observation = "The clock analysis shows the calculation and the records behind it." };
            });
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "TIME-012", Category = QualityCategory.Time, Severity = QualitySeverity.Low, Tolerated = 1, Limit = 50, Applicability = "Records that also contain the time when a collector received them",
            Title = "Records that arrive late", Description = "The collector received the record long after the event.",
            Impact = "An alert or a live view misses the event. A search right after an incident is incomplete without showing it.",
            Recommendation = "Reduce buffers and check the connection between the application and the collector.",
            Verification = "Share of records that arrived later than the setting.", Reference = QualityReference.OpenTelemetryLogs,
            Settings = [new("delay", "Tolerated delay", DetectorSettingKind.Duration, "1m", "Records that arrive later are reported")],
        }, c =>
        {
            var tolerated = c.Values.Duration("delay");
            c.Judge(r => r.Entry.Timestamp is not { } time || r[FieldRole.IngestionTime] is not { } text ? RuleVerdict.NotApplicable
                : ParseArrival(text) is not { } arrival ? RuleVerdict.Unknown : RuleVerdict.Of(arrival - time <= tolerated));
        }),
    ];

    private static DateTimeOffset? ParseArrival(string text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 1_000_000_000_000_000_000 ? DateTimeOffset.UnixEpoch.AddTicks(number / 100)
        : DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    private static RuleResult Minority(
        QualityRuleContext c, ServiceCollector services, Func<ObservedService, long> total, Func<ObservedService, long> affected, Func<ObservedService, IEnumerable<(string Note, LogEntry Example)>> examples)
    {
        var tally = c.NewTally();
        foreach (var s in services.Services)
        {
            if (total(s) is var count && count < c.Profile.MinimumSample)
            {
                continue;
            }

            tally.Add(s.Name, null, count, affected(s));
            foreach (var (note, example) in affected(s) > 0 ? examples(s) : [])
            {
                tally.AddEvidence(s.Name, c.EvidenceOf(example, note));
            }
        }

        return tally.Applicable > 0 ? RuleResult.From(tally)
            : services.WithoutTimeText > 0 ? RuleResult.Unavailable("The sources do not deliver the original text, so it is not known how times are written.")
            : RuleResult.NotApplicable("No service has enough records with a time as text.");
    }

    private static IEnumerable<(string, LogEntry)> ByZone(ObservedService s) => new[] { true, false }.SelectMany(hasZone =>
        s.TimeExamples.Where(e => IsZoned(e.Key) == hasZone).Take(1).Select(e => (hasZone ? "with a zone" : "without a zone", e.Value)));

    private static bool IsZoned(string format) => format.EndsWith('Z') || format.Contains('±') || format.EndsWith("UTC", StringComparison.OrdinalIgnoreCase) || format.EndsWith("GMT", StringComparison.OrdinalIgnoreCase);

    /// <summary>Formats without their zone, the most frequent first.</summary>
    private static List<(string Format, long Count, LogEntry Example)> Formats(ObservedService s) => s.TimeFormats.GroupBy(f => WithoutZone(f.Key))
        .Select(g => (g.Key, Count: g.Sum(f => f.Value), s.TimeExamples[g.First().Key])).OrderByDescending(f => f.Count).ThenBy(f => f.Key, StringComparer.Ordinal).ToList();

    private static string WithoutZone(string format)
    {
        var zone = format.IndexOf('±');
        return (zone > 0 ? format[..zone] : format.TrimEnd('Z')).TrimEnd();
    }
}
