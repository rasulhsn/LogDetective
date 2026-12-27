namespace LogDetective.Domain.Workspaces;

public enum BookmarkKind
{
    Record = 0,
    ErrorGroup = 1,
}

public sealed record Bookmark
{
    public required string Id { get; init; }

    public required BookmarkKind Kind { get; init; }

    /// <summary>Record id or error fingerprint.</summary>
    public required string Target { get; init; }

    public required string Title { get; init; }

    public string? SourceId { get; init; }

    public string? Comment { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}
