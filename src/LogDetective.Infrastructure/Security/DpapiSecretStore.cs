using System.Security.Cryptography;
using System.Text;
using Dapper;
using LogDetective.Application.Abstractions;
using LogDetective.Infrastructure.Storage;

namespace LogDetective.Infrastructure.Security;

/// <summary>
/// Protects secrets with Windows DPAPI (current user scope) before they reach the local database (section 21.1).
/// Only the opaque reference is stored in source configurations and workspace documents.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class DpapiSecretStore(SqliteDatabase database) : ISecretStore
{
    private static readonly byte[] Entropy = "LogDetective.Secrets.v1"u8.ToArray();

    public async Task<string> StoreAsync(string secret, string? existingReference, CancellationToken cancellationToken)
    {
        EnsureWindows();
        var reference = existingReference ?? $"secret:{Guid.NewGuid():N}";
        var protectedValue = ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser);

        await using var connection = await database.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO secrets (reference, protected_value, created_at) VALUES (@reference, @protectedValue, @now)
            ON CONFLICT (reference) DO UPDATE SET protected_value = excluded.protected_value;
            """,
            new { reference, protectedValue, now = SqliteWorkspaceRepository.FormatTime(DateTimeOffset.UtcNow) },
            cancellationToken: cancellationToken));
        return reference;
    }

    public async Task<string?> GetAsync(string reference, CancellationToken cancellationToken)
    {
        EnsureWindows();
        await using var connection = await database.OpenAsync(cancellationToken);
        var protectedValue = await connection.ExecuteScalarAsync<byte[]?>(new CommandDefinition(
            "SELECT protected_value FROM secrets WHERE reference = @reference;", new { reference },
            cancellationToken: cancellationToken));
        if (protectedValue is null)
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(protectedValue, Entropy, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException)
        {
            // Protected by another Windows user or machine: the secret must be entered again.
            return null;
        }
    }

    public async Task DeleteAsync(string reference, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM secrets WHERE reference = @reference;", new { reference }, cancellationToken: cancellationToken));
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Secret protection requires Windows DPAPI.");
        }
    }
}
