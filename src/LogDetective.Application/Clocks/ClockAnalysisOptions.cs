namespace LogDetective.Application.Clocks;

/// <summary>
/// Limits of the clock analysis. They are the documented criteria of the evidence levels, see docs/clock-analysis.md.
/// </summary>
public sealed record ClockAnalysisOptions
{
    /// <summary>Differences up to this are never reported; ordinary time synchronization is not more exact.</summary>
    public TimeSpan Tolerance { get; init; } = TimeSpan.FromMilliseconds(5);

    /// <summary>A sample is an outlier when it misses the model by more than this many robust deviations.</summary>
    public double OutlierDeviations { get; init; } = 4;

    public int StrongSamples { get; init; } = 30;

    public int ModerateSamples { get; init; } = 10;

    public int WeakSamples { get; init; } = 3;

    /// <summary>Largest share of rejected samples for strong evidence.</summary>
    public double StrongRejectedShare { get; init; } = 0.1;

    /// <summary>Largest share of rejected samples for moderate evidence.</summary>
    public double ModerateRejectedShare { get; init; } = 0.25;

    /// <summary>Largest half width of the range, as a share of the offset, for strong evidence.</summary>
    public double StrongUncertaintyShare { get; init; } = 0.5;

    /// <summary>
    /// An inner span without a known kind may outlive its caller. When inner spans end late, this is taken for a clock that
    /// is ahead only if the delay hardly varies: its robust deviation must stay below this share of the offset.
    /// </summary>
    public double NestedVariation { get; init; } = 0.1;

    /// <summary>Samples needed before a drift or a sudden change is considered.</summary>
    public int ModelSamples { get; init; } = 20;

    /// <summary>Samples needed on each side of a sudden change.</summary>
    public int SegmentSamples { get; init; } = 8;

    /// <summary>Shortest observation in which a drift can be told from noise.</summary>
    public TimeSpan ModelSpan { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>A drift or change must reduce the unexplained rest to this share of what a constant offset leaves.</summary>
    public double ModelImprovement { get; init; } = 0.5;

    /// <summary>Time zones differ by multiples of this.</summary>
    public TimeSpan TimeZoneStep { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>The smallest difference that is considered a time zone.</summary>
    public TimeSpan SmallestTimeZoneOffset { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>How far an offset may be from a whole time zone step.</summary>
    public TimeSpan TimeZoneTolerance { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>A file whose time jumps back by at least this and stays there had its clock changed.</summary>
    public TimeSpan SmallestStep { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Records after a jump back that must stay in the past before it counts as a change of the clock.</summary>
    public int RecordsAfterStep { get; init; } = 10;

    /// <summary>Records that arrive later than this after they were written are reported as delayed.</summary>
    public TimeSpan IngestionDelay { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Fields that contain the time of arrival at a collector.</summary>
    public IReadOnlyList<string> IngestionTimeFields { get; init; } =
        ["event.ingested", "ingested_at", "ingest_time", "ingestion_time", "received_at", "observed_timestamp", "observed_time_unix_nano"];

    /// <summary>Records of one clock whose original text is examined for a time zone and precision.</summary>
    public int ExaminedTexts { get; init; } = 2_000;

    /// <summary>Supporting records kept per finding.</summary>
    public int MaxEvidence { get; init; } = 200;

    /// <summary>Points kept for a chart.</summary>
    public int MaxPoints { get; init; } = 1_000;
}
