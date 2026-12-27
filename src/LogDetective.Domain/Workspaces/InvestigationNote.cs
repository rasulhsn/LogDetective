namespace LogDetective.Domain.Workspaces;

public sealed record InvestigationNote
{
    public required string Id { get; init; }

    public required string Text { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}
