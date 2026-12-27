namespace LogDetective.Domain.Sources;

public sealed record LogSourceMetadata
{
    public string? Description { get; init; }

    public IReadOnlyList<SourceField> Fields { get; init; } = [];

    /// <summary>Additional provider facts, such as detected encoding or parser.</summary>
    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();
}

public sealed record SourceField(string Name, string? Type = null, string? MappedTo = null);
