using System.Text.Json;
using Dapper;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Settings;
using LogDetective.Application.Workspaces;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Storage;

public sealed class SqliteSettingsStore(SqliteDatabase database, ILogger<SqliteSettingsStore> logger) : ISettingsStore
{
    private const string Key = "app";

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var json = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT value FROM settings WHERE key = @Key;", new { Key }, cancellationToken: cancellationToken));
        if (json is null)
        {
            return new AppSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<AppSettings>(json, WorkspaceSerializer.Options) ?? new AppSettings();
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Stored settings could not be read; defaults are used until settings are saved again");
            return new AppSettings();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(settings, WorkspaceSerializer.Options);
        await using var connection = await database.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO settings (key, value) VALUES (@Key, @json) ON CONFLICT (key) DO UPDATE SET value = excluded.value;",
            new { Key, json }, cancellationToken: cancellationToken));
    }
}
