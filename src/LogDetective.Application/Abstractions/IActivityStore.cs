using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Abstractions;

/// <summary>Query history (FR-062) and recently used items (FR-005).</summary>
public interface IActivityStore
{
    Task AddQueryHistoryAsync(string workspaceId, QueryDefinition query, CancellationToken cancellationToken);

    Task<IReadOnlyList<QueryHistoryItem>> GetQueryHistoryAsync(
        string workspaceId, int limit, CancellationToken cancellationToken);

    Task AddRecentItemAsync(RecentItem item, CancellationToken cancellationToken);

    Task<IReadOnlyList<RecentItem>> GetRecentItemsAsync(
        RecentItemKind? kind, int limit, CancellationToken cancellationToken);
}

public sealed record QueryHistoryItem(long Id, QueryDefinition Query, DateTimeOffset ExecutedAt);

public enum RecentItemKind
{
    Workspace = 0,
    File = 1,
    Folder = 2,
    Source = 3,
}

public sealed record RecentItem(RecentItemKind Kind, string Value, string DisplayName, DateTimeOffset OpenedAt);
