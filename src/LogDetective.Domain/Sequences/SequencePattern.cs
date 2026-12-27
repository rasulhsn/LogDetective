namespace LogDetective.Domain.Sequences;

/// <summary>
/// A saved event pattern. The definition is the text of an LDQL <c>SEQUENCE</c> clause, so patterns and queries share one
/// language, one validator and one engine.
/// </summary>
public sealed record SequencePattern
{
    private const int MaxHistory = 50;

    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? Description { get; init; }

    public required string Definition { get; init; }

    /// <summary>Optional LDQL condition that limits the records the pattern looks at.</summary>
    public string? Filter { get; init; }

    public int Version { get; init; } = 1;

    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Earlier versions, newest first.</summary>
    public IReadOnlyList<SequencePatternVersion> History { get; init; } = [];

    /// <summary>A changed pattern becomes a new version; the current one moves to the history.</summary>
    public SequencePattern Revise(string definition, string? filter, DateTimeOffset now) =>
        definition == Definition && filter == Filter
            ? this
            : this with
            {
                Definition = definition,
                Filter = filter,
                Version = Version + 1,
                UpdatedAt = now,
                History = History.Prepend(new SequencePatternVersion(Version, Definition, Filter, UpdatedAt)).Take(MaxHistory).ToList(),
            };
}

public sealed record SequencePatternVersion(int Version, string Definition, string? Filter, DateTimeOffset SavedAt);
