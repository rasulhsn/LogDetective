namespace LogDetective.Domain.Analysis;

/// <summary>Describes what a set of results or statistics represents (FR-084).</summary>
public enum ResultAccuracy
{
    /// <summary>Aggregated exactly by the source system.</summary>
    ExactSourceAggregation = 0,

    /// <summary>Computed exactly from all locally available records.</summary>
    ExactLocal = 1,

    /// <summary>Computed from a sample.</summary>
    Sampled = 2,

    /// <summary>Computed from an incomplete result (limit reached, cancelled or a source failed).</summary>
    Partial = 3,
}
