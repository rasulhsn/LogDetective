using LogDetective.Application.Sequences;

namespace LogDetective.Application.Tests;

public class SequenceEvaluatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly ObservedPeriod Wide = new(T0.AddHours(-1), T0.AddHours(1));

    private static EventNode E(int index, EventRole role = EventRole.Required, int min = 1, int max = 1, TimeSpan? within = null) =>
        new(index, ((char)('A' + index)).ToString()) { Role = role, MinCount = min, MaxCount = max, Within = within };

    private static SequencePlan Abc(TimeSpan? within = null) => new([E(0), E(1), E(2)]) { Within = within ?? TimeSpan.FromSeconds(30) };

    /// <summary>"A0 B1.5" means A at 0 s and B at 1.5 s; "." matches no step.</summary>
    private static IReadOnlyList<SequenceMatch> Run(SequencePlan plan, string events, ObservedPeriod? period = null) =>
        SequenceEvaluator.Evaluate(plan, ["k"], events.Split(' ').Select(e =>
        {
            var time = T0.AddSeconds(double.Parse(e[1..], System.Globalization.CultureInfo.InvariantCulture));
            return new SequenceInput(time, e[0] == '.' ? 0 : 1UL << (e[0] - 'A'), TestData.Entry(e, timestamp: time));
        }), period ?? Wide);

    private static SequenceMatch One(SequencePlan plan, string events, ObservedPeriod? period = null) => Assert.Single(Run(plan, events, period));

    [Fact]
    public void Complete()
    {
        var match = One(Abc(), "A0 B1 C2");
        Assert.Equal(SequenceOutcome.Complete, match.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(2), match.Duration);
        Assert.Empty(match.Issues);
    }

    [Fact]
    public void The_order_of_arrival_does_not_matter() => Assert.Equal(SequenceOutcome.Complete, One(Abc(), "C2 A0 B1").Outcome);

    [Fact]
    public void Missing_event_names_the_broken_transition()
    {
        var match = One(Abc(), "A0 B1");
        Assert.Equal(SequenceOutcome.Incomplete, match.Outcome);
        Assert.Equal(["C"], match.Missing);
        Assert.Equal("B → C", match.BrokenTransition);
    }

    [Fact]
    public void Missing_middle_event_is_found_when_a_later_one_was_seen() => Assert.Equal(["B"], One(Abc(), "A0 C2").Missing);

    [Fact]
    public void A_late_event_is_a_timeout_and_not_missing()
    {
        var match = One(Abc(), "A0 B1 C45");
        Assert.Equal(SequenceOutcome.Timeout, match.Outcome);
        Assert.Empty(match.Missing);
    }

    [Fact]
    public void A_step_can_have_its_own_time_limit()
    {
        var plan = new SequencePlan([E(0), E(1, within: TimeSpan.FromSeconds(5))]);
        Assert.Equal(SequenceOutcome.Complete, One(plan, "A0 B5").Outcome);
        Assert.Equal(SequenceOutcome.Timeout, One(plan, "A0 B6").Outcome);
    }

    [Fact]
    public void Wrong_order_is_reported_unless_clocks_may_differ()
    {
        Assert.Equal(SequenceOutcome.OutOfOrder, One(Abc(), "A0 C1 B2").Outcome);
        var tolerant = new SequencePlan([E(0), E(1), E(2)]) { Tolerance = TimeSpan.FromSeconds(1) };
        Assert.Equal(SequenceOutcome.Complete, One(tolerant, "A0 C1 B2").Outcome);
    }

    [Fact]
    public void Undecided_when_the_records_end_or_begin_too_soon()
    {
        Assert.Equal(SequenceOutcome.Open, One(Abc(), "A0 B1", new(T0.AddHours(-1), T0.AddSeconds(10))).Outcome);
        Assert.Equal(SequenceOutcome.Open, One(Abc(), "B1 C2", new(T0, T0.AddHours(1))).Outcome);
        Assert.Equal(SequenceOutcome.Incomplete, One(Abc(), "B1 C2").Outcome);
    }

    [Fact]
    public void Repeats_are_duplicates_or_a_new_sequence()
    {
        Assert.Equal(SequenceOutcome.Duplicate, One(Abc(), "A0 A0.5 B1 C2").Outcome);
        Assert.Equal([SequenceOutcome.Complete, SequenceOutcome.Incomplete], Run(Abc(), "A0 B1 C2 A3 B4").Select(m => m.Outcome));
    }

    [Fact]
    public void Overlapping_sequences_are_kept_apart()
    {
        var plan = new SequencePlan([E(0), E(1), E(2)]) { Overlapping = true, Within = TimeSpan.FromSeconds(30) };
        var matches = Run(plan, "A0 A1 B2 B3 C4 C5");
        Assert.Equal(2, matches.Count);
        Assert.All(matches, m => Assert.Equal(SequenceOutcome.Complete, m.Outcome));
        Assert.Equal([4d, 4d], matches.Select(m => m.Duration.TotalSeconds));
    }

    [Theory]
    [InlineData("A0 B1", SequenceOutcome.Incomplete)]
    [InlineData("A0 B1 B2", SequenceOutcome.Complete)]
    [InlineData("A0 B1 B2 B3", SequenceOutcome.Complete)]
    [InlineData("A0 B1 B2 B3 B4", SequenceOutcome.Duplicate)]
    public void Expected_counts(string events, SequenceOutcome outcome) =>
        Assert.Equal(outcome, One(new SequencePlan([E(0), E(1, min: 2, max: 3)]) { Within = TimeSpan.FromSeconds(30) }, events).Outcome);

    [Fact]
    public void Optional_events_may_be_absent()
    {
        var plan = new SequencePlan([E(0), E(1, EventRole.Optional), E(2)]);
        Assert.Equal(SequenceOutcome.Complete, One(plan, "A0 C1").Outcome);
        Assert.Equal(SequenceOutcome.Complete, One(plan, "A0 B0.5 C1").Outcome);
    }

    [Fact]
    public void A_forbidden_event_counts_only_between_its_neighbours()
    {
        var plan = new SequencePlan([E(0), E(1, EventRole.Forbidden), E(2)]);
        Assert.Equal(SequenceOutcome.Violated, One(plan, "A0 B1 C2").Outcome);
        Assert.Equal(SequenceOutcome.Complete, One(plan, "A0 C2 B3").Outcome);
    }

    [Fact]
    public void Parallel_branches_may_interleave()
    {
        // A, then (B then C) and D in any order, then E
        var plan = new SequencePlan([E(0), new BranchNode(true, [[E(1), E(2)], [E(3)]]), E(4)]) { Within = TimeSpan.FromSeconds(30) };
        Assert.Equal(SequenceOutcome.Complete, One(plan, "A0 B1 D2 C3 E4").Outcome);
        Assert.Equal(["D"], One(plan, "A0 B1 C3 E4").Missing);
        Assert.Equal(SequenceOutcome.OutOfOrder, One(plan, "A0 C1 B2 D3 E4").Outcome);
    }

    [Fact]
    public void One_of_several_branches_is_enough()
    {
        var plan = new SequencePlan([E(0), new BranchNode(false, [[E(1), E(2)], [E(3)]]), E(4)]) { Within = TimeSpan.FromSeconds(30) };
        Assert.Equal(SequenceOutcome.Complete, One(plan, "A0 D1 E2").Outcome);
        Assert.Equal(["B or D"], One(plan, "A0 E2").Missing);
        Assert.Equal(["C"], One(plan, "A0 B1 E2").Missing);
    }

    [Fact]
    public void Strict_patterns_report_records_that_match_nothing()
    {
        var plan = new SequencePlan([E(0), E(1)]) { Strict = true };
        Assert.Equal(SequenceOutcome.Violated, One(plan, "A0 .1 B2").Outcome);
    }

    [Fact]
    public void Many_repeats_are_evaluated_quickly()
    {
        var events = string.Join(' ', Enumerable.Range(0, 20_000).Select(i => $"{(char)('A' + i % 3)}{i}"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(6667, Run(new SequencePlan([E(0), E(1), E(2)]), events).Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }
}
