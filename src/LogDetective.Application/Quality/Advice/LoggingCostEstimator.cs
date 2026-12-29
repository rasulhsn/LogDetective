using System.Globalization;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality;

/// <param name="IngestPerMonth">Price of what is taken in during 30 days.</param>
/// <param name="StoragePerMonth">Monthly price of everything that is kept once the retention period is filled.</param>
public sealed record CostAmount(double GigabytesPerMonth, double StoredGigabytes, double IngestPerMonth, double StoragePerMonth)
{
    public double PerMonth => IngestPerMonth + StoragePerMonth;
}

/// <param name="Saving">What the selected templates cost. Null when none is selected.</param>
/// <param name="Assumptions">Must be shown together with the amounts.</param>
public sealed record CostEstimate(string Currency, CostAmount Total, CostAmount? Saving, IReadOnlyList<string> Assumptions);

/// <summary>
/// Projects the volume of the analyzed records to a month. The prices come from the user: no price list is built in, because
/// it would be out of date soon and differs by contract.
/// </summary>
public static class LoggingCostEstimator
{
    public const double DaysPerMonth = 30;

    /// <summary>A shorter period says nothing about a day.</summary>
    public static readonly TimeSpan ShortestPeriod = TimeSpan.FromMinutes(10);

    private const double Gigabyte = 1_000_000_000;

    /// <param name="removed">Templates that would no longer be written.</param>
    /// <param name="removedShare">Share of their records that would no longer be written, from 0 to 1.</param>
    /// <returns>The estimate, or the reason why there is none.</returns>
    public static (CostEstimate? Estimate, string? Problem) Estimate(QualityAnalysis analysis, LoggingCost cost, IReadOnlyCollection<TemplateVolume> removed, double removedShare = 1)
    {
        if (Validate(cost) is { } invalid)
        {
            return (null, invalid);
        }

        var volume = analysis.Volume;
        if (volume is not { First: { } first, Last: { } last } || last - first < ShortestPeriod)
        {
            return (null, $"The records cover less than {ShortestPeriod.TotalMinutes:0} minutes, or have no times. That is too short to project a month.");
        }

        var days = (last - first).TotalDays;
        var isSample = analysis.Scope.Mode == QualityMode.Sample && analysis.Scope.SampleShare is > 0 and < 1;
        var perDay = 1 / days / (isSample ? analysis.Scope.SampleShare : 1);
        CostAmount AmountOf(double bytes)
        {
            var daily = bytes * perDay / Gigabyte;
            var stored = daily * cost.RetentionDays * cost.StoredShare;
            return new(daily * DaysPerMonth, stored, daily * DaysPerMonth * cost.IngestPerGigabyte, stored * cost.StoragePerGigabyteMonth);
        }

        List<string> assumptions =
        [
            string.Create(CultureInfo.InvariantCulture, $"The records cover {Period(last - first)}. The same volume per day is assumed for a month of {DaysPerMonth:0} days; nights, weekends and peaks outside this period are not known."),
            string.Create(CultureInfo.InvariantCulture, $"Stored data is counted with {cost.StoredShare * 100:0.#} % of the original size and kept for {cost.RetentionDays:0.#} days. This is what you entered, not a measurement."),
            "One gigabyte is 1,000,000,000 bytes of the original text. Indexes, replicas, network traffic, queries and discounts are not included.",
        ];
        if (isSample)
        {
            assumptions.Add(string.Create(CultureInfo.InvariantCulture, $"Only a sample was analyzed; the volume was projected from {analysis.Scope.SampleShare * 100:0.##} % of the records."));
        }
        else if (analysis.Scope.Mode == QualityMode.Quick)
        {
            assumptions.Add("Only the first records of each source were read. When the sources cover different periods, the volume per day is inaccurate.");
        }

        if (!analysis.IsComplete)
        {
            assumptions.Add("The analysis is not complete, so records and their volume are missing.");
        }

        if (volume.IsEstimated)
        {
            assumptions.Add("Some sources do not deliver the original text. The size of their records was estimated from the fields.");
        }

        CostAmount? saving = null;
        if (removed.Count > 0)
        {
            removedShare = Math.Clamp(removedShare, 0, 1);
            saving = AmountOf(removed.Sum(t => (double)t.Bytes) * removedShare);
            assumptions.Add(string.Create(CultureInfo.InvariantCulture, $"The saving assumes that {removedShare * 100:0.#} % of the records of the {removed.Count} selected {(removed.Count == 1 ? "template" : "templates")} are no longer written. Check first that nobody needs them."));
        }

        return (new CostEstimate(cost.Currency, AmountOf(volume.Bytes), saving, assumptions), null);
    }

    /// <summary>The problem with the entered values, or null.</summary>
    public static string? Validate(LoggingCost cost) =>
        cost is not { IngestPerGigabyte: >= 0 and < 1e6, StoragePerGigabyteMonth: >= 0 and < 1e6 } ? "Enter prices from 0 on."
        : cost.RetentionDays is not (> 0 and <= 36_500) ? "Enter a retention of at least one day."
        : cost.StoredShare is not (> 0 and <= 10) ? "Enter the stored size as a share of the original size, for example 20 %."
        : string.IsNullOrWhiteSpace(cost.Currency) || cost.Currency.Length > 8 ? "Enter a currency, for example EUR."
        : null;

    private static string Period(TimeSpan period) => FormattableString.Invariant(
        period.TotalDays >= 2 ? $"{period.TotalDays:0.#} days" : period.TotalHours >= 2 ? $"{period.TotalHours:0.#} hours" : (FormattableString)$"{period.TotalMinutes:0} minutes");
}
