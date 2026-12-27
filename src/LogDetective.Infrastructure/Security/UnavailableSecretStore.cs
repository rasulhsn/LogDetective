using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;

namespace LogDetective.Infrastructure.Security;

/// <summary>Used where Windows DPAPI is not available: secrets are refused rather than stored unprotected.</summary>
public sealed class UnavailableSecretStore : ISecretStore
{
    public Task<string> StoreAsync(string secret, string? existingReference, CancellationToken cancellationToken) =>
        throw new LogSourceException(SourceErrorCategory.LocalStorage, "Protected secret storage is only available on Windows.");

    public Task<string?> GetAsync(string reference, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task DeleteAsync(string reference, CancellationToken cancellationToken) => Task.CompletedTask;
}
