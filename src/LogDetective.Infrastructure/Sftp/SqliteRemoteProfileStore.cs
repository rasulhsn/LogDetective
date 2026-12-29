using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using LogDetective.Application.Remote;
using LogDetective.Infrastructure.Storage;

namespace LogDetective.Infrastructure.Sftp;

/// <summary>Keeps profiles in the local database. They hold no secrets, only the reference to one.</summary>
public sealed class SqliteRemoteProfileStore(SqliteDatabase database, TimeProvider time) : IRemoteProfileStore
{
    private const int MaxRecent = 20;
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public async Task<IReadOnlyList<RemoteConnectionProfile>> GetAllAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<string>(new CommandDefinition(
            "SELECT document FROM remote_profiles ORDER BY name COLLATE NOCASE, id;", cancellationToken: cancellationToken));
        return [.. rows.Select(Read).OfType<RemoteConnectionProfile>()];
    }

    public async Task<RemoteConnectionProfile?> GetAsync(string id, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var document = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT document FROM remote_profiles WHERE id = @id;", new { id }, cancellationToken: cancellationToken));
        return document is null ? null : Read(document);
    }

    public async Task SaveAsync(RemoteConnectionProfile profile, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO remote_profiles (id, name, document) VALUES (@Id, @Name, @document)
            ON CONFLICT (id) DO UPDATE SET name = excluded.name, document = excluded.document;
            """,
            new { profile.Id, profile.Name, document = JsonSerializer.Serialize(profile, Json) }, cancellationToken: cancellationToken));
    }

    public async Task DeleteAsync(string id, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("DELETE FROM remote_profiles WHERE id = @id;", new { id }, cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<RemoteLocation>> GetLocationsAsync(string profileId, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var rows = (await connection.QueryAsync<(string Path, long Favourite, string VisitedAt)>(new CommandDefinition(
            "SELECT path, favourite, visited_at FROM remote_locations WHERE profile_id = @profileId;", new { profileId }, cancellationToken: cancellationToken)))
            .Select(r => new RemoteLocation(r.Path, r.Favourite != 0, SqliteWorkspaceRepository.ParseTime(r.VisitedAt))).ToList();
        return [.. rows.Where(r => r.IsFavourite).OrderBy(r => r.Path, StringComparer.Ordinal), .. rows.Where(r => !r.IsFavourite).OrderByDescending(r => r.VisitedAt)];
    }

    public Task SetFavouriteAsync(string profileId, string path, bool favourite, CancellationToken cancellationToken) => WriteLocationAsync(
        """
        INSERT INTO remote_locations (profile_id, path, favourite, visited_at) VALUES (@profileId, @path, @favourite, @now)
        ON CONFLICT (profile_id, path) DO UPDATE SET favourite = excluded.favourite;
        """, profileId, path, favourite, cancellationToken);

    public Task AddRecentAsync(string profileId, string path, CancellationToken cancellationToken) => WriteLocationAsync(
        """
        INSERT INTO remote_locations (profile_id, path, favourite, visited_at) VALUES (@profileId, @path, 0, @now)
        ON CONFLICT (profile_id, path) DO UPDATE SET visited_at = excluded.visited_at;
        DELETE FROM remote_locations WHERE profile_id = @profileId AND favourite = 0 AND path NOT IN (
            SELECT path FROM remote_locations WHERE profile_id = @profileId AND favourite = 0 ORDER BY visited_at DESC LIMIT @max);
        """, profileId, path, false, cancellationToken);

    private async Task WriteLocationAsync(string sql, string profileId, string path, bool favourite, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(sql,
            new { profileId, path, favourite = favourite ? 1 : 0, now = SqliteWorkspaceRepository.FormatTime(time.GetUtcNow()), max = MaxRecent }, cancellationToken: cancellationToken));
    }

    private static RemoteConnectionProfile? Read(string document)
    {
        try
        {
            return JsonSerializer.Deserialize<RemoteConnectionProfile>(document, Json);
        }
        catch (JsonException)
        {
            // A damaged profile must not hide the others; the source that uses it reports that it is missing.
            return null;
        }
    }
}
