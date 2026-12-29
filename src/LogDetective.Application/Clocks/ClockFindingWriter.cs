using LogDetective.Application.Fields;

namespace LogDetective.Application.Clocks;

/// <summary>Turns numbers into findings that say what was seen, how it was calculated and what it does not prove.</summary>
internal sealed class ClockFindingWriter(ClockAnalysisOptions options)
{
    private const string OnlyDifferences = "Only differences between clocks can be observed. The reference itself may be the wrong one.";

    public IReadOnlyList<ClockFinding> Write(IReadOnlyList<ClockResult> clocks, IReadOnlyList<ClockPair> pairs)
    {
        var findings = new List<ClockFinding>();
        foreach (var clock in clocks)
        {
            if (!clock.IsReference)
            {
                findings.AddRange(Compare(clock));
            }

            findings.AddRange(Examine(clock));
        }

        findings.AddRange(Unexplained(clocks, pairs));
        findings.AddRange(Precision(clocks));
        findings.AddRange(Groups(clocks));
        return findings.OrderByDescending(f => f.IsClockIssue).ThenByDescending(f => f.Evidence).ThenBy(f => f.Kind).ThenBy(f => f.Origin, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private IEnumerable<ClockFinding> Compare(ClockResult clock)
    {
        var last = clock.Path[^1];
        if (last.Model != ClockModel.Constant)
        {
            var isDrift = last.Model == ClockModel.Drift;
            yield return New(clock, isDrift ? ClockIssueKind.Drift : ClockIssueKind.SuddenChange,
                isDrift ? $"The clock of {clock.Origin} seems to drift by {DurationText.HumanizeSigned(last.DriftPerHour)} per hour"
                        : $"The clock of {clock.Origin} seems to have changed by {DurationText.HumanizeSigned(last.Step)}",
                [
                    OnlyDifferences,
                    isDrift ? "A change of the network delay in one direction looks the same as a drift."
                            : "A new network route or a restarted container can look like a changed clock.",
                    "One correction cannot repair this: the offset is not the same for every record.",
                ],
                ["Check the time synchronization (NTP) of the host and its log for corrections of the clock.", "Compare with a period before and after."]);
        }

        if (!clock.IsOffsetCertain)
        {
            yield break;
        }

        var zone = ClockTimeZone.Nearest(clock.Estimate, clock.Lower, clock.Upper, options);
        var isAhead = clock.Lower > TimeSpan.Zero;
        var amount = clock.Estimate is { } e ? $"about {DurationText.Humanize(e.Duration())}" : $"at least {DurationText.Humanize((isAhead ? clock.Lower : clock.Upper)!.Value.Duration())}";
        if (zone is { } z)
        {
            yield return New(clock, ClockIssueKind.TimeZone, $"The times of {clock.Origin} are probably in another time zone ({DurationText.HumanizeSigned(z)})",
                [OnlyDifferences, "A clock that is wrong by a whole number of quarter hours would look the same."],
                [
                    clock.Facts.Zone is ZoneUse.Missing or ZoneUse.Mixed
                        ? "The original text states no zone. Set the time zone of the source, or let the application write UTC with an offset."
                        : "Check the time zone of the application, its container and the reader of the log.",
                    "Until then a correction can be used for this workspace.",
                ]);
        }
        else if (last.Model == ClockModel.Constant)
        {
            yield return New(clock, ClockIssueKind.Offset, $"The clock of {clock.Origin} seems to be {amount} {(isAhead ? "ahead of" : "behind")} {clock.Reference}",
                [
                    OnlyDifferences,
                    clock.Estimate is null ? "The records lead in one direction only, so this is a limit and not a value."
                        : "The value assumes that a request and its response take about the same time. The range does not need this assumption.",
                    .. clock.Path.Any(p => p.RoundTrips == 0 && p.Estimate is not null) ? ["The logs do not say that the caller waited. If it did not, the offset can be smaller."] : Array.Empty<string>(),
                    .. clock.Facts.Hosts.Count > 1 ? [$"The records come from {clock.Facts.Hosts.Count} hosts, whose clocks can differ. Compare by host to see them one by one."] : Array.Empty<string>(),
                ],
                [
                    "Check the time synchronization (NTP) of both hosts.",
                    clock.SuggestedCorrection is null ? "Look for requests with a response between the two, which would give a value." : "Look at the corrected timeline before you approve the correction.",
                ]);
        }
    }

    private static ClockFinding New(ClockResult clock, ClockIssueKind kind, string title, IReadOnlyList<string> limitations, IReadOnlyList<string> next) => new()
    {
        Kind = kind, Origin = clock.Origin, Reference = clock.Reference, Title = title, Estimate = clock.Estimate, Lower = clock.Lower, Upper = clock.Upper,
        Samples = clock.Samples, Rejected = clock.Rejected, Evidence = clock.Evidence,
        Explanation = (clock.Path.Count > 1 ? $"There is no direct comparison; the way leads over {string.Join(" → ", clock.Path.Select(p => p.From).Append(clock.Origin))} and the ranges add up. " : string.Empty) +
                      string.Join(" ", clock.Path.Select(p => clock.Path.Count > 1 ? $"{p.From} → {p.To}: {p.Calculation}" : p.Calculation)) + $" Range: {ClockFinding.Describe(clock.Lower, clock.Upper)}.",
        Limitations = limitations, NextSteps = next,
        Records = clock.Path[^1].Evidences.SelectMany(s => new[] { s.Cause, s.Effect }).Distinct().ToList(),
    };

    // ---- Facts about single clocks -----------------------------------------------------------------------------

    private IEnumerable<ClockFinding> Examine(ClockResult clock)
    {
        var facts = clock.Facts;
        if (facts.Zone is ZoneUse.Missing or ZoneUse.Mixed)
        {
            yield return Fact(ClockIssueKind.MissingTimeZone, $"The timestamps of {clock.Origin} {(facts.Zone == ZoneUse.Mixed ? "sometimes " : string.Empty)}state no time zone",
                "The original text of the records contains a date and a time without an offset or a Z. Log Detective uses the time zone set for the source.",
                facts.Records - facts.WithoutTimestamp,
                ["Wrong settings of the source shift every record by whole hours, and records around a change to summer time are ambiguous."],
                ["Write timestamps in UTC with an offset, for example 2026-01-31T09:30:00.123Z.", "Check \"Times without a zone\" in the settings of the source."]);
        }

        if (facts.UnreadTimestamps > 0)
        {
            yield return Fact(ClockIssueKind.UnreadableTimestamps, $"{facts.UnreadTimestamps:N0} records of {clock.Origin} contain a time that was not read",
                "The text looks like a timestamp, but the format was not recognized. This is a matter of reading the log, not of a clock.", facts.UnreadTimestamps,
                ["Only a part of the records was examined.", "The text can also be a date inside a message."], ["Create a parser profile for this source that says where the timestamp is."]);
        }

        if (facts.JumpBack is { } jump)
        {
            yield return Fact(ClockIssueKind.SuddenChange, $"The time of {clock.Origin} jumps back by {DurationText.Humanize(jump)}",
                $"After {facts.JumpBackAt:yyyy-MM-dd HH:mm:ss.fff} UTC the following records of the same file are older and stay older.", 1,
                ["One jump is one observation. A file that was put together from several logs, or repeated input, looks the same.", "A jump forward cannot be told from a pause."],
                ["Check the host for a correction of its clock at that time.", "Check whether the file was copied together."]);
        }

        if (facts.OutOfOrder > 0)
        {
            yield return Fact(ClockIssueKind.OutOfOrder, $"{facts.OutOfOrder:N0} records of {clock.Origin} are not in order of time",
                $"Single records are older than the record before them in the same file, by up to {DurationText.Humanize(facts.LargestDisorder)}. Later records are in order again, so this is a matter of writing or delivery and not of the clock.",
                facts.OutOfOrder, ["Several threads or processes that share a file cause this in normal operation."], ["Sort by time before you read a sequence of events.", "Do not conclude an order from the position in the file."]);
        }

        if (facts.Delayed > 0)
        {
            yield return Fact(ClockIssueKind.DelayedIngestion, $"{facts.Delayed:N0} records of {clock.Origin} arrived late",
                $"The collector received them up to {DurationText.Humanize(facts.LargestDelay)} after the time in the record.", facts.Delayed,
                ["A clock of the sender that is behind the collector looks the same."], ["Check the queue and the retry settings of the log shipper.", "Search by event time and not by arrival time."]);
        }

        if (facts.NegativeDurations > 0)
        {
            yield return Fact(ClockIssueKind.NegativeDuration, $"{facts.NegativeDurations:N0} records of {clock.Origin} state a negative duration",
                "The end lies before the start inside one record. A clock that changed during the operation causes this, and so does a start time taken from another machine.",
                facts.NegativeDurations, ["The records do not say which of the two times is wrong."], ["Measure durations with a monotonic clock and not with the time of day."]);
        }

        ClockFinding Fact(ClockIssueKind kind, string title, string explanation, int count, IReadOnlyList<string> limitations, IReadOnlyList<string> next) => new()
        {
            Kind = kind, Origin = clock.Origin, Title = title, Explanation = explanation, Samples = count, Limitations = limitations, NextSteps = next,
            Records = facts.Examples.GetValueOrDefault(kind, []),
            Evidence = count >= options.StrongSamples ? ClockEvidence.Strong : count >= options.ModerateSamples ? ClockEvidence.Moderate : ClockEvidence.Weak,
        };
    }

    // ---- Everything else ---------------------------------------------------------------------------------------

    /// <summary>Contradictions that no supported offset explains.</summary>
    private IEnumerable<ClockFinding> Unexplained(IReadOnlyList<ClockResult> clocks, IReadOnlyList<ClockPair> pairs) => pairs
        .Where(p => !p.IsOffsetCertain && p.Evidences.Any(s => s.Contradiction is not null) && !clocks.Any(c => c.IsOffsetCertain && c.Path.Contains(p)))
        .Select(p =>
        {
            var against = p.Evidences.Where(s => s.Contradiction is not null).ToList();
            return new ClockFinding
            {
                Kind = ClockIssueKind.InsufficientEvidence, Origin = p.To, Reference = p.From, Lower = p.Lower, Upper = p.Upper, Samples = p.Samples, Rejected = p.Rejected, Evidence = ClockEvidence.Insufficient,
                Title = $"{against.Count:N0} records of {p.From} and {p.To} contradict their order, but no offset can be concluded",
                Explanation = $"{string.Join(", ", against.GroupBy(s => s.Contradiction!.Value).Select(g => $"{g.Count():N0} × {Name(g.Key)}"))}. {p.Calculation}",
                Limitations = [$"At least {options.WeakSamples} samples that agree are needed.", "Records that are written late, wrong identifiers and repeated messages can cause the same picture."],
                NextSteps = ["Look at the records one by one.", "Load a longer period, so that more requests are included."],
                Records = against.SelectMany(s => new[] { s.Cause, s.Effect }).Distinct().ToList(),
            };
        });

    public static string Name(ClockContradiction kind) => kind switch
    {
        ClockContradiction.ChildBeforeParent => "child span before its parent",
        ClockContradiction.ResponseBeforeRequest => "response earlier than it was sent",
        ClockContradiction.ConsumerBeforeProducer => "message received before it was sent",
        _ => "effect before its cause",
    };

    private static IEnumerable<ClockFinding> Precision(IReadOnlyList<ClockResult> clocks)
    {
        var known = clocks.Where(c => c.Facts.Precision is not null).ToList();
        if (known.Count < 2 || known.Min(c => c.Facts.Precision) is not { } finest || finest > TimeSpan.FromMilliseconds(10))
        {
            yield break;
        }

        foreach (var clock in known.Where(c => c.Facts.Precision >= TimeSpan.FromSeconds(1)))
        {
            yield return new ClockFinding
            {
                Kind = ClockIssueKind.Precision, Origin = clock.Origin, Samples = clock.Facts.Records - clock.Facts.WithoutTimestamp, Evidence = ClockEvidence.Strong,
                Title = $"The timestamps of {clock.Origin} have a precision of {DurationText.Humanize(clock.Facts.Precision!.Value)}",
                Explanation = $"Other clocks here write units of {DurationText.Humanize(finest)}. Events within the same {DurationText.Humanize(clock.Facts.Precision.Value)} have no order. The ranges of the offsets include this uncertainty.",
                Limitations = ["The precision is read from the values. A source that happens to log on whole seconds looks the same."],
                NextSteps = ["Write at least milliseconds."],
            };
        }
    }

    private static IEnumerable<ClockFinding> Groups(IReadOnlyList<ClockResult> clocks)
    {
        var groups = clocks.GroupBy(c => c.Group).ToList();
        if (groups.Count < 2)
        {
            yield break;
        }

        var alone = groups.Where(g => g.Count() == 1).Select(g => g.First().Origin).ToList();
        foreach (var group in groups.Skip(1).Where(g => g.Count() > 1))
        {
            yield return Separate(group.First().Reference, $"{string.Join(", ", group.Select(c => c.Origin))} cannot be compared with {groups[0].First().Reference}",
                "They have related records among themselves, but none with the first group. Offsets are given relative to a reference of their own.");
        }

        if (alone.Count > 0)
        {
            yield return Separate(alone[0], alone.Count == 1 ? $"{alone[0]} cannot be compared with any other clock" : $"{alone.Count} clocks cannot be compared: {string.Join(", ", alone.Take(10))}{(alone.Count > 10 ? " …" : string.Empty)}",
                "No usable relationship with other records was found. Their clocks can be right or wrong.");
        }

        static ClockFinding Separate(string origin, string title, string explanation) => new()
        {
            Kind = ClockIssueKind.NotComparable, Origin = origin, Title = title, Explanation = explanation, Evidence = ClockEvidence.Insufficient,
            Limitations = ["Missing relationships do not mean that the clocks are equal."],
            NextSteps = ["Pass a trace or correlation ID on to this service.", "Add a correlation rule if the records share another identifier."],
        };
    }
}
