namespace LogDetective.Domain.Relationships;

/// <summary>How far a relationship between records can be trusted.</summary>
public enum RelationshipKind
{
    /// <summary>Both records state the relationship through an identifier that belongs to one operation.</summary>
    Confirmed = 0,

    /// <summary>The records share a value that other operations can have too. Plausible, not proven.</summary>
    Inferred = 1,

    /// <summary>A record refers to something that was not found.</summary>
    Unknown = 2,
}

/// <summary>
/// States when records belong together. Data, not code: users create, change and share rules.
/// </summary>
public sealed record CorrelationRule
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? Description { get; init; }

    public bool IsEnabled { get; init; } = true;

    /// <summary>Every part must match for two records to be related.</summary>
    public IReadOnlyList<CorrelationKeyPart> Parts { get; init; } = [];

    /// <summary>
    /// True when the value identifies one operation, such as a trace ID. Such relationships are confirmed; all others
    /// are inferred, whatever their weight.
    /// </summary>
    public bool IsUniqueIdentifier { get; init; }

    /// <summary>How strongly a shared value suggests a relationship, from 0 to 1. Used for inferred relationships.</summary>
    public double Weight { get; init; } = 0.7;

    /// <summary>Longest time between related records that follow each other. Null means no limit.</summary>
    public TimeSpan? Window { get; init; }

    /// <summary>True when the rule leads from a cause to its effects, such as from a parent span to its children.</summary>
    public bool IsDirected => Parts.Any(p => p.TargetFields.Count > 0);

    /// <summary>Rules of a new workspace. They are ordinary rules and can be changed or deleted.</summary>
    public static IReadOnlyList<CorrelationRule> Standard { get; } =
    [
        new() { Id = "trace", Name = "Trace ID", Description = "Records of the same distributed trace", IsUniqueIdentifier = true, Parts = [new([new("trace_id")])] },
        new()
        {
            Id = "parent-span", Name = "Parent span", Description = "From a span to the spans it started", IsUniqueIdentifier = true,
            Parts = [new([new("trace_id")]) { TargetFields = [new("trace_id")] }, new([new("span_id")]) { TargetFields = [new("parent_span_id")] }],
        },
        new() { Id = "correlation", Name = "Correlation ID", Description = "Records with the same correlation or request ID", IsUniqueIdentifier = true, Parts = [new([new("correlation_id")])] },
    ];
}

/// <summary>One value that must be equal.</summary>
/// <param name="Fields">Fields that hold the value. Different sources can use different names; the first one with a value is used.</param>
public sealed record CorrelationKeyPart(IReadOnlyList<CorrelationField> Fields)
{
    /// <summary>Fields of the effect in a directed rule. Empty when both records use <see cref="Fields"/>.</summary>
    public IReadOnlyList<CorrelationField> TargetFields { get; init; } = [];
}

/// <param name="Expression">
/// An LDQL expression: a field, a virtual field, or an extraction such as <c>regex_extract(message, "order (\d+)")</c>.
/// </param>
/// <param name="Origin">Name of a source or service. Null means every record.</param>
public sealed record CorrelationField(string Expression, string? Origin = null);

/// <summary>A known difference between the clock of a source or service and the reference clock.</summary>
/// <param name="Origin">Name of a service, source or host.</param>
/// <param name="Correction">Added to every timestamp of that origin before records are ordered.</param>
public sealed record ClockCorrection(string Origin, TimeSpan Correction);

/// <summary>Limits of relationship analysis.</summary>
public sealed record RelationshipSettings
{
    /// <summary>Inferred relationships that may be followed one after another.</summary>
    public int MaxHops { get; init; } = 2;

    /// <summary>Inferred relationships with a lower score are left out.</summary>
    public double MinimumScore { get; init; } = 0.3;

    /// <summary>An inferred value shared by more operations than this relates nothing.</summary>
    public int MaxSharedBy { get; init; } = 20;

    public IReadOnlyList<ClockCorrection> ClockCorrections { get; init; } = [];

    /// <summary>False shows original timestamps everywhere and keeps the corrections for later.</summary>
    public bool UseClockCorrections { get; init; } = true;
}
