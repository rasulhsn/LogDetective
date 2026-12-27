using System.Text.Json;
using Dapper;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Workspaces;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Infrastructure.Storage;

public sealed class SqliteActivityStore(SqliteDatabase database) : IActivityStore
{
    private const int MaxHistoryPerWorkspace = 200;
    private const int MaxRecentItems = 100;

    public async Task AddQueryHistoryAsync(string workspaceId, QueryDefinition query, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(query, WorkspaceSerializer.Options);
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        // Re-running the same query moves it to the top instead of duplicating it.
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM query_history WHERE workspace_id = @workspaceId AND query_json = @json;",
            new { workspaceId, json }, transaction, cancellationToken: cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO query_history (workspace_id, query_json, executed_at) VALUES (@workspaceId, @json, @now);",
            new { workspaceId, json, now = SqliteWorkspaceRepository.FormatTime(DateTimeOffset.UtcNow) },
            transaction, cancellationToken: cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition(
            """
            DELETE FROM query_history WHERE workspace_id = @workspaceId AND id NOT IN (
                SELECT id FROM query_history WHERE workspace_id = @workspaceId ORDER BY id DESC LIMIT @max);
            """,
            new { workspaceId, max = MaxHistoryPerWorkspace }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<QueryHistoryItem>> GetQueryHistoryAsync(string workspaceId, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<(long Id, string QueryJson, string ExecutedAt)>(new CommandDefinition(
            "SELECT id, query_json, executed_at FROM query_history WHERE workspace_id = @workspaceId ORDER BY id DESC LIMIT @limit;",
            new { workspaceId, limit }, cancellationToken: cancellationToken));

        var items = new List<QueryHistoryItem>();
        foreach (var row in rows)
        {
            try
            {
                var query = JsonSerializer.Deserialize<QueryDefinition>(row.QueryJson, WorkspaceSerializer.Options);
                if (query is not null)
                {
                    items.Add(new QueryHistoryItem(row.Id, query, SqliteWorkspaceRepository.ParseTime(row.ExecutedAt)));
                }
            }
            catch (JsonException)
            {
                // A damaged history entry is skipped; it is not worth failing the whole list.
            }
        }

        return items;
    }

    public async Task AddRecentItemAsync(RecentItem item, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO recent_items (kind, value, display_name, opened_at) VALUES (@kind, @value, @name, @openedAt)
            ON CONFLICT (kind, value) DO UPDATE SET display_name = excluded.display_name, opened_at = excluded.opened_at;
            """,
            new
            {
                kind = (int)item.Kind,
                value = item.Value,
                name = item.DisplayName,
                openedAt = SqliteWorkspaceRepository.FormatTime(item.OpenedAt),
            },
            transaction, cancellationToken: cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition(
            """
            DELETE FROM recent_items WHERE rowid NOT IN (
                SELECT rowid FROM recent_items ORDER BY opened_at DESC LIMIT @max);
            """,
            new { max = MaxRecentItems }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<RecentItem>> GetRecentItemsAsync(RecentItemKind? kind, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<(long Kind, string Value, string DisplayName, string OpenedAt)>(new CommandDefinition(
            """
            SELECT kind, value, display_name, opened_at FROM recent_items
            WHERE @kind IS NULL OR kind = @kind ORDER BY opened_at DESC LIMIT @limit;
            """,
            new { kind = kind is null ? (int?)null : (int)kind.Value, limit }, cancellationToken: cancellationToken));

        return rows.Select(r => new RecentItem(
            (RecentItemKind)r.Kind, r.Value, r.DisplayName, SqliteWorkspaceRepository.ParseTime(r.OpenedAt))).ToList();
    }
}
