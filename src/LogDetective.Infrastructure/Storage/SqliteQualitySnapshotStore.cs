using System.IO.Compression;
using System.Text.Json;
using Dapper;
using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Application.Workspaces;
using LogDetective.Domain.Quality;
using Microsoft.Data.Sqlite;

namespace LogDetective.Infrastructure.Storage;

public sealed class SqliteQualitySnapshotStore(SqliteDatabase database) : IQualitySnapshotStore
{
    /// <summary>Raised when an older application could not read the document.</summary>
    private const int FormatVersion = 1;

    public async Task<IReadOnlyList<QualitySnapshotInfo>> ListAsync(string workspaceId, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<Row>(new CommandDefinition(
            """
            SELECT id AS Id, name AS Name, saved_at AS SavedAt, score AS Score, grade AS Grade, profile AS Profile, scope AS Scope, records AS Records, LENGTH(document) AS Size
            FROM quality_snapshots WHERE workspace_id = @workspaceId ORDER BY saved_at DESC, rowid DESC;
            """,
            new { workspaceId }, cancellationToken: cancellationToken));
        return rows.Select(r => new QualitySnapshotInfo(
            r.Id, r.Name, SqliteWorkspaceRepository.ParseTime(r.SavedAt), r.Score, (QualityGrade)r.Grade, r.Profile, r.Scope, r.Records, r.Size)).ToList();
    }

    public async Task<QualitySnapshot?> GetAsync(string id, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<DocumentRow>(new CommandDefinition(
            "SELECT name AS Name, saved_at AS SavedAt, format AS Format, document AS Document FROM quality_snapshots WHERE id = @id;", new { id }, cancellationToken: cancellationToken));
        if (row is null)
        {
            return null;
        }

        if (row.Format > FormatVersion)
        {
            throw new InvalidDataException($"The result '{row.Name}' was saved by a newer version of Log Detective. Update the application to open it.");
        }

        try
        {
            await using var stream = new GZipStream(new MemoryStream(row.Document), CompressionMode.Decompress);
            var analysis = await JsonSerializer.DeserializeAsync<QualityAnalysis>(stream, WorkspaceSerializer.Options, cancellationToken) ?? throw new JsonException("The document is empty.");
            return new QualitySnapshot(id, row.Name, SqliteWorkspaceRepository.ParseTime(row.SavedAt), analysis);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"The result '{row.Name}' cannot be read. The stored data was left unchanged.", ex);
        }
    }

    public async Task<int> SaveAsync(string workspaceId, QualitySnapshot snapshot, SnapshotRetention retention, CancellationToken cancellationToken)
    {
        using var document = new MemoryStream();
        await using (var stream = new GZipStream(document, CompressionLevel.Optimal, leaveOpen: true))
        {
            await JsonSerializer.SerializeAsync(stream, snapshot.Analysis, WorkspaceSerializer.Options, cancellationToken);
        }

        await using var connection = await database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO quality_snapshots (id, workspace_id, name, saved_at, score, grade, profile, scope, records, format, document)
            VALUES (@Id, @workspaceId, @Name, @SavedAt, @Score, @Grade, @Profile, @Scope, @Records, @FormatVersion, @Document);
            """,
            new
            {
                snapshot.Id, workspaceId, snapshot.Name, SavedAt = SqliteWorkspaceRepository.FormatTime(snapshot.SavedAt), Score = snapshot.Analysis.Score.Value,
                Grade = (int)snapshot.Analysis.Score.Grade, Profile = snapshot.Analysis.ProfileName, Scope = snapshot.Analysis.Scope.Description, snapshot.Analysis.Records,
                FormatVersion, Document = document.ToArray(),
            },
            transaction, cancellationToken: cancellationToken));
        var deleted = await DeleteExpiredAsync(connection, transaction, workspaceId, retention, snapshot.SavedAt, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return deleted;
    }

    public async Task DeleteAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("DELETE FROM quality_snapshots WHERE id IN @ids;", new { ids }, cancellationToken: cancellationToken));
    }

    public async Task<int> DeleteExpiredAsync(string workspaceId, SnapshotRetention retention, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        return await DeleteExpiredAsync(connection, null, workspaceId, retention, now, cancellationToken);
    }

    private static Task<int> DeleteExpiredAsync(SqliteConnection connection, SqliteTransaction? transaction, string workspaceId, SnapshotRetention retention, DateTimeOffset now, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition(
            """
            DELETE FROM quality_snapshots WHERE workspace_id = @workspaceId AND (
                saved_at < @oldest OR
                id NOT IN (SELECT id FROM quality_snapshots WHERE workspace_id = @workspaceId ORDER BY saved_at DESC, rowid DESC LIMIT @count));
            """,
            new { workspaceId, count = Math.Max(1, retention.MaxCount), oldest = retention.MaxDays > 0 ? SqliteWorkspaceRepository.FormatTime(now.AddDays(-retention.MaxDays)) : string.Empty },
            transaction, cancellationToken: cancellationToken));

    private sealed class Row
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string SavedAt { get; set; } = "";
        public double? Score { get; set; }
        public long Grade { get; set; }
        public string Profile { get; set; } = "";
        public string Scope { get; set; } = "";
        public long Records { get; set; }
        public long Size { get; set; }
    }

    private sealed class DocumentRow
    {
        public string Name { get; set; } = "";
        public string SavedAt { get; set; } = "";
        public long Format { get; set; }
        public byte[] Document { get; set; } = [];
    }
}
