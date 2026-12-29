using System.Text.Json;
using Dapper;
using LogDetective.Application.Remote;
using LogDetective.Infrastructure.Security;
using LogDetective.Infrastructure.Storage;

namespace LogDetective.Infrastructure.Sftp;

public sealed class SqliteTrustedHostStore(SqliteDatabase database, ILocalDataProtector protector) : ITrustedHostStore
{
    public async Task<TrustedHostRecord?> FindAsync(string host, int port, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var entry = await connection.ExecuteScalarAsync<byte[]?>(new CommandDefinition(
            "SELECT protected_entry FROM trusted_hosts WHERE host = @host AND port = @port;", new { host = Key(host), port }, cancellationToken: cancellationToken));
        return entry is null ? null : Read(Key(host), port, entry);
    }

    public async Task<IReadOnlyList<TrustedHostRecord>> GetAllAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<(string Host, long Port, byte[] Entry)>(new CommandDefinition(
            "SELECT host, port, protected_entry FROM trusted_hosts ORDER BY host, port;", cancellationToken: cancellationToken));
        return [.. rows.Select(r => Read(r.Host, (int)r.Port, r.Entry))];
    }

    public async Task TrustAsync(TrustedHost host, CancellationToken cancellationToken)
    {
        var name = Key(host.Host);
        var entry = protector.Protect(JsonSerializer.SerializeToUtf8Bytes(host with { Host = name }), Purpose(name, host.Port));
        await using var connection = await database.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO trusted_hosts (host, port, protected_entry) VALUES (@name, @port, @entry)
            ON CONFLICT (host, port) DO UPDATE SET protected_entry = excluded.protected_entry;
            """,
            new { name, port = host.Port, entry }, cancellationToken: cancellationToken));
    }

    public async Task RemoveAsync(string host, int port, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM trusted_hosts WHERE host = @host AND port = @port;", new { host = Key(host), port }, cancellationToken: cancellationToken));
    }

    private TrustedHostRecord Read(string host, int port, byte[] entry)
    {
        try
        {
            return new TrustedHostRecord(host, port,
                protector.Unprotect(entry, Purpose(host, port)) is { } json ? JsonSerializer.Deserialize<TrustedHost>(json) : null);
        }
        catch (JsonException)
        {
            return new TrustedHostRecord(host, port, null);
        }
    }

    private static string Key(string host) => host.Trim().ToLowerInvariant();

    private static string Purpose(string host, int port) => $"LogDetective.TrustedHost.v1|{host}|{port}";
}
