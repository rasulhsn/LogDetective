namespace LogDetective.Domain.Fields;

/// <summary>
/// A calculated field defined in a workspace. The value is an LDQL expression evaluated for each record, so one
/// mechanism covers extraction (<c>regex_extract</c>, <c>json_extract</c>), mapping and calculation.
/// </summary>
public sealed record VirtualField
{
    public required string Id { get; init; }

    /// <summary>The name used in queries. Letters, digits and underscores.</summary>
    public required string Name { get; init; }

    public required string Expression { get; init; }

    public string? Description { get; init; }

    public bool IsEnabled { get; init; } = true;
}
