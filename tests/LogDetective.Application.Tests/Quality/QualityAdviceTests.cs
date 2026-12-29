using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Tests.Quality;

public class QualityAdviceTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 2, 0, 0, 0, TimeSpan.Zero);
    private static readonly LoggingCost Prices = new() { Currency = "EUR", IngestPerGigabyte = 2, StoragePerGigabyteMonth = 0.1, RetentionDays = 90, StoredShare = 0.5 };

    private static QualityAnalysis Analysis(TimeSpan period, long bytes, QualityMode mode = QualityMode.Full, double share = 1, bool isComplete = true) => new()
    {
        ProfileId = "p", ProfileName = "p", ProfileFingerprint = "f", IsComplete = isComplete, Records = 10, Score = new QualityScore(),
        Scope = new AnalyzedScope { Description = "d", Mode = mode, SampleShare = share },
        Volume = new VolumeReport { Records = 10, Bytes = bytes, First = Start, Last = Start + period },
    };

    private static TemplateVolume Template(long bytes) => new("t", 1, bytes, 0.5, LogSeverity.Information, false, false, [], 1);

    [Theory]
    [MemberData(nameof(Topics))]
    public void Every_topic_has_an_example_for_every_library(QualityTopic topic)
    {
        var examples = QualityExamples.For(topic, [FrameworkHints.Python]);
        Assert.Equal(FrameworkHints.All.Order(), examples.Select(e => e.Framework).Order());
        Assert.Equal(FrameworkHints.Python, examples[0].Framework);
        Assert.All(examples, e => Assert.False(string.IsNullOrWhiteSpace(e.Before) || string.IsNullOrWhiteSpace(e.After) || e.Before == e.After));
    }

    public static TheoryData<QualityTopic> Topics() => new(Enum.GetValues<QualityTopic>());

    [Fact]
    public void Costs_are_projected_to_a_month()
    {
        // 6 GB in two days are 3 GB per day: 90 GB taken in per month, and 3 * 90 days * 0.5 = 135 GB stored.
        var (estimate, problem) = LoggingCostEstimator.Estimate(Analysis(TimeSpan.FromDays(2), 6_000_000_000), Prices, []);
        Assert.Null(problem);
        Assert.Equal((90, 135, 180, 13.5), (Math.Round(estimate!.Total.GigabytesPerMonth, 6), Math.Round(estimate.Total.StoredGigabytes, 6), Math.Round(estimate.Total.IngestPerMonth, 6), Math.Round(estimate.Total.StoragePerMonth, 6)));
        Assert.Equal(193.5, estimate.Total.PerMonth, 6);
        Assert.Null(estimate.Saving);
        Assert.Contains(estimate.Assumptions, a => a.Contains("2 days"));
        Assert.Contains(estimate.Assumptions, a => a.Contains("50 % of the original size"));
    }

    [Fact]
    public void Savings_count_only_the_selected_templates()
    {
        var (estimate, _) = LoggingCostEstimator.Estimate(Analysis(TimeSpan.FromDays(2), 6_000_000_000), Prices, [Template(2_000_000_000), Template(1_000_000_000)], 0.8);
        Assert.Equal(193.5 * 0.5 * 0.8, estimate!.Saving!.PerMonth, 6);
        Assert.Contains(estimate.Assumptions, a => a.Contains("80 % of the records of the 2 selected templates"));
    }

    [Fact]
    public void Samples_and_missing_records_are_disclosed()
    {
        var (sample, _) = LoggingCostEstimator.Estimate(Analysis(TimeSpan.FromDays(2), 600_000_000, QualityMode.Sample, 0.1), Prices, []);
        Assert.Equal(193.5, sample!.Total.PerMonth, 6);
        Assert.Contains(sample.Assumptions, a => a.Contains("projected from 10 %"));
        var (partial, _) = LoggingCostEstimator.Estimate(Analysis(TimeSpan.FromDays(2), 6, QualityMode.Quick, isComplete: false), Prices, []);
        Assert.Contains(partial!.Assumptions, a => a.Contains("first records of each source"));
        Assert.Contains(partial.Assumptions, a => a.Contains("not complete"));
    }

    [Fact]
    public void No_projection_from_a_few_minutes_or_wrong_values()
    {
        Assert.Contains("too short", LoggingCostEstimator.Estimate(Analysis(TimeSpan.FromMinutes(5), 6), Prices, []).Problem);
        foreach (var wrong in new[] { Prices with { IngestPerGigabyte = -1 }, Prices with { RetentionDays = 0 }, Prices with { StoredShare = double.NaN }, Prices with { Currency = " " }, Prices with { StoragePerGigabyteMonth = double.PositiveInfinity } })
        {
            Assert.NotNull(LoggingCostEstimator.Estimate(Analysis(TimeSpan.FromDays(1), 6), wrong, []).Problem);
        }
    }
}
