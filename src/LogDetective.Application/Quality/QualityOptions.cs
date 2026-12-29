namespace LogDetective.Application.Quality;

/// <summary>Limits that keep the memory of an analysis bounded, however many records are read.</summary>
public sealed record QualityOptions
{
    public const int MaxEvidenceLimit = 500;

    /// <summary>Examples kept per finding. Null: as many as the workspace says.</summary>
    public int? EvidenceLimit { get; init; }

    /// <summary>One service must not take the place of the others, so each gets a part of the examples.</summary>
    internal int EvidencePerService => Math.Max(5, (EvidenceLimit ?? 0) / 6);

    /// <summary>Longest text of an example.</summary>
    public int EvidenceLength { get; init; } = 600;

    /// <summary>Records kept to put operations together. Beyond this, whole operations are sampled.</summary>
    public int OperationRecords { get; init; } = 60_000;

    /// <summary>Records of one batch.</summary>
    public int BatchSize { get; init; } = 512;

    /// <summary>Threads that examine batches at the same time.</summary>
    public int Workers { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);

    /// <summary>How often results are shown while the analysis runs.</summary>
    public TimeSpan PreviewInterval { get; init; } = TimeSpan.FromSeconds(3);
}
