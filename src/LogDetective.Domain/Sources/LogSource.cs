namespace LogDetective.Domain.Sources;

/// <summary>A configured log source inside a workspace.</summary>
public sealed record LogSource
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    /// <summary>Identifier of the connector that serves this source (for example "file").</summary>
    public required string ProviderId { get; init; }

    public required LogSourceType Type { get; init; }

    public required LogSourceConfiguration Configuration { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public bool IsEnabled { get; init; } = true;

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// Copies the source configuration under a new id and name. The credential reference is deliberately
    /// dropped: duplicating a source never duplicates its credentials (FR-006).
    /// </summary>
    public LogSource Duplicate(string newName, DateTimeOffset now) => this with
    {
        Id = NewId(),
        Name = newName,
        CreatedAt = now,
        Configuration = Configuration with { CredentialReference = null },
    };
}
