using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Abstractions;

public interface IWorkspaceRepository
{
    Task<IReadOnlyList<WorkspaceSummary>> ListAsync(CancellationToken cancellationToken);

    Task<Workspace?> GetAsync(string id, CancellationToken cancellationToken);

    /// <summary>Inserts or replaces the workspace atomically.</summary>
    Task SaveAsync(Workspace workspace, CancellationToken cancellationToken);

    Task DeleteAsync(string id, CancellationToken cancellationToken);
}

public sealed record WorkspaceSummary(
    string Id,
    string Name,
    string? Description,
    int SourceCount,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? LastOpenedAt);
