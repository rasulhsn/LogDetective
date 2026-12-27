using System.Globalization;
using Dapper;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Workspaces;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Infrastructure.Storage;

/// <summary>
/// Stores each workspace as one JSON document plus indexed summary columns. A document that cannot be read is
/// reported, never overwritten or deleted silently (section 5.2).
/// </summary>
public sealed class SqliteWorkspaceRepository(SqliteDatabase database) : IWorkspaceRepository
{
    public async Task<IReadOnlyList<WorkspaceSummary>> ListAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<SummaryRow>(new CommandDefinition(
            """
            SELECT id AS Id, name AS Name, description AS Description, source_count AS SourceCount,
                   updated_at AS UpdatedAt, last_opened_at AS LastOpenedAt
            FROM workspaces ORDER BY COALESCE(last_opened_at, updated_at) DESC;
            """,
            cancellationToken: cancellationToken));

        return rows.Select(r => new WorkspaceSummary(
            r.Id, r.Name, r.Description, (int)r.SourceCount, ParseTime(r.UpdatedAt), ParseNullableTime(r.LastOpenedAt))).ToList();
    }

    public async Task<Workspace?> GetAsync(string id, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var document = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT document FROM workspaces WHERE id = @id;", new { id }, cancellationToken: cancellationToken));
        if (document is null)
        {
            return null;
        }

        try
        {
            return WorkspaceSerializer.Deserialize(document);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new InvalidDataException($"Workspace '{id}' could not be read. The stored data was left unchanged.", ex);
        }
    }

    public async Task SaveAsync(Workspace workspace, CancellationToken cancellationToken)
    {
        var document = WorkspaceSerializer.Serialize(workspace);
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO workspaces (id, name, description, source_count, created_at, updated_at, last_opened_at, document)
            VALUES (@Id, @Name, @Description, @SourceCount, @CreatedAt, @UpdatedAt, @LastOpenedAt, @Document)
            ON CONFLICT (id) DO UPDATE SET
                name = excluded.name,
                description = excluded.description,
                source_count = excluded.source_count,
                updated_at = excluded.updated_at,
                last_opened_at = excluded.last_opened_at,
                document = excluded.document;
            """,
            new
            {
                workspace.Id,
                workspace.Name,
                workspace.Description,
                SourceCount = workspace.Sources.Count,
                CreatedAt = FormatTime(workspace.CreatedAt),
                UpdatedAt = FormatTime(workspace.UpdatedAt),
                LastOpenedAt = workspace.LastOpenedAt is { } opened ? FormatTime(opened) : null,
                Document = document,
            },
            transaction,
            cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task DeleteAsync(string id, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("DELETE FROM query_history WHERE workspace_id = @id;", new { id }, transaction, cancellationToken: cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition("DELETE FROM recent_items WHERE kind = 0 AND value = @id;", new { id }, transaction, cancellationToken: cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition("DELETE FROM workspaces WHERE id = @id;", new { id }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
    }

    internal static string FormatTime(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    internal static DateTimeOffset ParseTime(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    internal static DateTimeOffset? ParseNullableTime(string? value) => value is null ? null : ParseTime(value);

    private sealed class SummaryRow
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Description { get; set; }
        public long SourceCount { get; set; }
        public string UpdatedAt { get; set; } = "";
        public string? LastOpenedAt { get; set; }
    }
}
