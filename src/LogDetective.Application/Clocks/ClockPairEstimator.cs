using LogDetective.Application.Common;
using LogDetective.Application.Fields;

namespace LogDetective.Application.Clocks;

/// <summary>
/// Estimates the offset between two clocks from pairs of related records.
/// <para>
/// A cause precedes its effect, so one direction gives an upper limit: the observed difference is the offset plus a delay
/// that is never negative. A response gives the lower limit. Only both together enclose the offset, as in the Network
/// Time Protocol. The delay itself is unknown, therefore one direction alone never yields a value.
/// </para>
/// </summary>
internal sealed class ClockPairEstimator(ClockAnalysisOptions options)
{
    private const int FitSamples = 300;
    private const int SplitCandidates = 100;

    /// <param name="samples">Samples of one pair, all in the same direction.</param>
    /// <param name="precisionFrom">Smallest unit of the timestamps; they are assumed to be cut off, not rounded.</param>
    public ClockPair Estimate(IReadOnlyList<ClockSample> samples, TimeSpan precisionFrom, TimeSpan precisionTo)
    {
        var ordered = samples.OrderBy(s => s.Time).ThenBy(s => s.Cause.RecordId, StringComparer.Ordinal).ThenBy(s => s.Effect.RecordId, StringComparer.Ordinal).ToList();
        var points = ordered.Select(s => new Point(s, s.Time.UtcTicks,
            s.Lower is { } l ? (l - precisionFrom).Ticks : null, s.Upper is { } u ? (u + precisionTo).Ticks : null)).ToList();
        var enclosed = points.Where(p => p is { Lower: not null, Upper: not null }).ToList();
        return enclosed.Count >= options.WeakSamples ? FromEnclosed(ordered, points, enclosed) : FromLimits(ordered, points);
    }

    // ---- Requests with responses -------------------------------------------------------------------------------

    private ClockPair FromEnclosed(List<ClockSample> samples, List<Point> points, List<Point> enclosed)
    {
        var fit = Fit(enclosed);
        var limit = Math.Max(options.Tolerance.Ticks, options.OutlierDeviations * fit.Deviation);

        // A sample whose range contains the model agrees with it, however wide the range is.
        var kept = enclosed.Where(p => Distance(p, fit.At(p.Time)) <= limit).ToList();
        if (kept.Count == 0)
        {
            return Unknown(samples, points.Count, "The samples contradict each other.");
        }

        // For a drift the range is around the offset at the end, for a change around the offset after it.
        var last = fit.At(enclosed[^1].Time);
        var recent = fit.Model == ClockModel.Step ? kept.Where(p => p.Time >= fit.SplitTime).ToList() : kept;
        recent = recent.Count == 0 ? kept : recent;
        double Shift(Point p) => fit.Model == ClockModel.Drift ? last - fit.At(p.Time) : 0;
        var lower = recent.Max(p => p.Lower!.Value + Shift(p));
        var upper = recent.Min(p => p.Upper!.Value + Shift(p));
        var center = Numbers.Median(recent.Select(p => p.Middle + Shift(p)));

        // One-way samples tighten the range unless they contradict it.
        var oneWay = points.Where(p => p.Lower is null || p.Upper is null).ToList();
        var usable = fit.Model == ClockModel.Constant
            ? oneWay.Where(p => (p.Upper is null || p.Upper >= lower - limit) && (p.Lower is null || p.Lower <= upper + limit)).ToList()
            : [];
        var rejected = enclosed.Count - kept.Count + (fit.Model == ClockModel.Constant ? oneWay.Count - usable.Count : 0);
        var isExact = lower <= upper;
        if (isExact)
        {
            center = Math.Clamp(center, lower, upper);
        }
        else
        {
            // No single offset satisfies every sample: the clocks or the network vary. The spread then is the uncertainty.
            var half = Math.Max((lower - upper) / 2, 2 * fit.Deviation);
            (lower, upper) = (center - half, center + half);
        }

        var used = kept.Count + usable.Count;
        var roundTrips = kept.Count(p => p.Sample.Relation == ClockRelation.RoundTrip);
        if (roundTrips < options.WeakSamples && IsProbablyAsynchronous(kept, lower, upper, center, fit.Deviation))
        {
            return FromLimits(samples, points.Select(p => p.Sample.Relation == ClockRelation.Nested ? p.Sample.IsReversed ? p with { Upper = null } : p with { Lower = null } : p).ToList()) with
            {
                Calculation = "Inner spans end after the span that started them, with very different delays. They probably went on without their caller, so only the start gives a limit.",
            };
        }

        var certain = lower > options.Tolerance.Ticks || upper < -options.Tolerance.Ticks;
        var share = (double)rejected / (used + rejected);
        var half2 = (upper - lower) / 2;
        var evidence =
            roundTrips >= options.StrongSamples && share <= options.StrongRejectedShare && (!certain || half2 <= options.StrongUncertaintyShare * Math.Abs(center)) ? ClockEvidence.Strong
            : kept.Count >= options.ModerateSamples && share <= options.ModerateRejectedShare ? ClockEvidence.Moderate
            : ClockEvidence.Weak;
        var isKept = kept.Select(p => p.Sample).ToHashSet(ReferenceEqualityComparer.Instance);
        return new ClockPair
        {
            From = samples[0].From, To = samples[0].To,
            Estimate = Ticks(center), Lower = Ticks(lower), Upper = Ticks(upper),
            Model = fit.Model, DriftPerHour = fit.Model == ClockModel.Drift ? Ticks(fit.Slope * TimeSpan.TicksPerHour) : TimeSpan.Zero,
            Step = fit.Model == ClockModel.Step ? Ticks(fit.After - fit.Before) : TimeSpan.Zero,
            StepAt = fit.Model == ClockModel.Step ? new DateTimeOffset((long)fit.SplitTime, TimeSpan.Zero) : null,
            Samples = used, RoundTrips = roundTrips, Rejected = rejected, Evidence = evidence, IsOffsetCertain = certain,
            Points = Spread(enclosed, options.MaxPoints).Select(p => new ClockPoint(p.Sample.Time, Ticks(p.Middle), !isKept.Contains(p.Sample))).ToList(),
            Evidences = Support(samples, isKept),
            Calculation = $"{enclosed.Count:N0} of {samples.Count:N0} samples enclose the offset, because {(roundTrips >= options.WeakSamples ? "a request leaves before it arrives and the answer returns after it was sent" : "one operation runs inside another")}. " +
                          (fit.Model switch
                          {
                              ClockModel.Drift => $"The offset grows evenly with time (Theil–Sen slope {DurationText.HumanizeSigned(Ticks(fit.Slope * TimeSpan.TicksPerHour))} per hour); the value is the one at the end. ",
                              ClockModel.Step => $"The offset changes once, from {DurationText.HumanizeSigned(Ticks(fit.Before))} to {DurationText.HumanizeSigned(Ticks(fit.After))}; the value is the one after the change. ",
                              _ => $"The median of their middles is {DurationText.HumanizeSigned(Ticks(center))}, with a robust deviation of {DurationText.Humanize(Ticks(fit.Deviation))}. ",
                          }) +
                          (isExact ? "Every sample that was used allows the range. " : "No single offset fits every sample, so the range is their spread. ") +
                          (rejected > 0 ? $"{rejected:N0} samples were rejected as outliers." : "No sample was rejected."),
        };
    }

    /// <summary>
    /// An inner span cannot start before its caller, but it can end after it. A clock that seems to be ahead for this reason
    /// alone needs a delay that is nearly the same every time.
    /// </summary>
    private bool IsProbablyAsynchronous(List<Point> kept, double lower, double upper, double center, double deviation)
    {
        var reversed = kept.Count(p => p.Sample.IsReversed) > kept.Count / 2;
        var isInnerAhead = reversed ? upper < -options.Tolerance.Ticks : lower > options.Tolerance.Ticks;
        return isInnerAhead && deviation > options.NestedVariation * Math.Abs(center);
    }

    // ---- One direction -----------------------------------------------------------------------------------------

    private ClockPair FromLimits(List<ClockSample> samples, List<Point> points)
    {
        var uppers = points.Where(p => p.Upper is not null).ToList();
        var lowers = points.Where(p => p.Lower is not null).ToList();
        var (upper, rejectedAbove) = Tightest([.. uppers.Select(p => p.Upper!.Value)]);
        var (lower, rejectedBelow) = Tightest([.. lowers.Select(p => -p.Lower!.Value)]);
        lower = -lower;
        var rejected = rejectedAbove + rejectedBelow;
        var used = points.Count - rejected;
        if (used < options.WeakSamples || lower > upper)
        {
            return Unknown(samples, rejected, lower > upper ? "The samples contradict each other: the limits exclude every offset." : $"{points.Count:N0} related records are too few.");
        }

        var tolerance = options.Tolerance.Ticks;
        var certain = upper < -tolerance || lower > tolerance;
        var isEnclosed = upper is not null && lower is not null;
        var contradicting = upper < -tolerance ? uppers.Count(p => p.Upper < -tolerance) : lower > tolerance ? lowers.Count(p => p.Lower > tolerance) : 0;
        var evidence = isEnclosed && used >= options.ModerateSamples && uppers.Count >= options.WeakSamples && lowers.Count >= options.WeakSamples ? ClockEvidence.Moderate
            : certain && contradicting >= options.StrongSamples && contradicting >= 0.9 * points.Count ? ClockEvidence.Moderate
            : certain || isEnclosed ? ClockEvidence.Weak
            : ClockEvidence.Insufficient;
        return new ClockPair
        {
            From = samples[0].From, To = samples[0].To,
            Estimate = isEnclosed ? Ticks((upper!.Value + lower!.Value) / 2) : null, Lower = Ticks(lower), Upper = Ticks(upper),
            Samples = used, Rejected = rejected, Evidence = evidence, IsOffsetCertain = certain,
            Evidences = Support(samples, null),
            Calculation = isEnclosed
                ? $"{uppers.Count:N0} samples in one direction and {lowers.Count:N0} in the other limit the offset from both sides. The value is the middle of the range."
                : $"All {used:N0} samples lead in one direction. The shortest observed difference is a limit for the offset; the time that the message needed is unknown, so there is no value.",
        };
    }

    /// <summary>
    /// The smallest limit that is not an outlier. Delays only make a limit larger, so a value far below the others is a
    /// broken timestamp rather than a fast message.
    /// </summary>
    private (double? Limit, int Rejected) Tightest(IReadOnlyList<double> limits)
    {
        if (limits.Count == 0)
        {
            return (null, 0);
        }

        var (median, deviation) = Numbers.Robust(limits);
        var least = median - Math.Max(options.Tolerance.Ticks, options.OutlierDeviations * deviation);
        var kept = limits.Where(l => l >= least).ToList();
        return (kept.Min(), limits.Count - kept.Count);
    }

    private static ClockPair Unknown(List<ClockSample> samples, int rejected, string reason) => new()
    {
        From = samples[0].From, To = samples[0].To, Samples = samples.Count - Math.Min(samples.Count, rejected), Rejected = rejected, Evidence = ClockEvidence.Insufficient,
        Evidences = samples, Calculation = reason,
    };

    /// <summary>Contradictions first: they are what a user wants to see.</summary>
    private List<ClockSample> Support(List<ClockSample> samples, HashSet<object?>? kept) =>
        samples.Where(s => kept is null || kept.Contains(s)).OrderBy(s => s.Contradiction is null).ThenBy(s => s.Time).Take(options.MaxEvidence).ToList();

    // ---- Constant, drift or sudden change ----------------------------------------------------------------------

    private Fitted Fit(List<Point> samples)
    {
        var values = Spread(samples, FitSamples);
        var median = Numbers.Median(values.Select(p => p.Middle));
        var constant = new Fitted(ClockModel.Constant, 0, median, 0, 0, 0, 0);
        constant = constant with { Deviation = Deviation(constant) };
        if (samples.Count < options.ModelSamples || samples[^1].Time - samples[0].Time < options.ModelSpan.Ticks)
        {
            return constant;
        }

        var best = constant;
        var bestRest = Rest(constant) * options.ModelImprovement;
        foreach (var candidate in new[] { Drift(), Step() }.OfType<Fitted>())
        {
            var rest = Rest(candidate);
            var effect = candidate.Model == ClockModel.Step ? Math.Abs(candidate.After - candidate.Before) : Math.Abs(candidate.Slope * (values[^1].Time - values[0].Time));
            if (rest < bestRest && effect > Math.Max(2 * options.Tolerance.Ticks, 6 * candidate.Deviation))
            {
                (best, bestRest) = (candidate, rest);
            }
        }

        return best;

        double Deviation(Fitted model) => 1.4826 * Numbers.Median(values.Select(p => Math.Abs(p.Middle - model.At(p.Time))));

        // The largest tenth is left out: outliers must not decide which model fits.
        double Rest(Fitted model) => values.Select(p => Math.Abs(p.Middle - model.At(p.Time))).Order().Take(Math.Max(1, values.Count * 9 / 10)).Average();

        Fitted? Drift()
        {
            var slopes = new List<double>(values.Count * values.Count / 2);
            for (var i = 0; i < values.Count; i++)
            {
                for (var j = i + 1; j < values.Count; j++)
                {
                    if (values[j].Time > values[i].Time)
                    {
                        slopes.Add((values[j].Middle - values[i].Middle) / (values[j].Time - values[i].Time));
                    }
                }
            }

            if (slopes.Count == 0)
            {
                return null;
            }

            var slope = Numbers.Median(slopes);
            var model = new Fitted(ClockModel.Drift, slope, Numbers.Median(values.Select(p => p.Middle - (slope * (p.Time - values[0].Time)))), values[0].Time, 0, 0, 0);
            return model with { Deviation = Deviation(model) };
        }

        Fitted? Step()
        {
            Fitted? found = null;
            var rest = double.MaxValue;
            var edge = Math.Max(1, Math.Min(options.SegmentSamples, values.Count / 3));
            var stride = Math.Max(1, values.Count / SplitCandidates);
            for (var split = edge; split <= values.Count - edge; split += stride)
            {
                var candidate = new Fitted(ClockModel.Step, 0, 0, 0, values[split].Time, Numbers.Median(values.Take(split).Select(p => p.Middle)), Numbers.Median(values.Skip(split).Select(p => p.Middle)));
                if (Rest(candidate) is var r && r < rest)
                {
                    (found, rest) = (candidate, r);
                }
            }

            return found is null ? null : found with { Deviation = Deviation(found) };
        }
    }

    /// <summary>Picks evenly spaced items, so the result does not depend on chance.</summary>
    private static List<T> Spread<T>(List<T> items, int count) =>
        items.Count <= count ? items : [.. Enumerable.Range(0, count).Select(i => items[(int)((long)i * (items.Count - 1) / (count - 1))])];

    private static double Distance(Point point, double value) => Math.Max(0, Math.Max(point.Lower!.Value - value, value - point.Upper!.Value));

    private static TimeSpan Ticks(double ticks) => TimeSpan.FromTicks((long)Math.Round(ticks));

    private static TimeSpan? Ticks(double? ticks) => ticks is { } t ? Ticks(t) : null;

    private sealed record Point(ClockSample Sample, double Time, double? Lower, double? Upper)
    {
        public double Middle => (Lower!.Value + Upper!.Value) / 2;
    }

    private sealed record Fitted(ClockModel Model, double Slope, double Intercept, double Origin, double SplitTime, double Before, double After)
    {
        public double Deviation { get; init; }

        public double At(double time) => Model switch
        {
            ClockModel.Step => time < SplitTime ? Before : After,
            ClockModel.Drift => Intercept + (Slope * (time - Origin)),
            _ => Intercept,
        };
    }
}
