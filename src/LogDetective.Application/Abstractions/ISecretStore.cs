namespace LogDetective.Application.Abstractions;

/// <summary>
/// Protected storage for passwords and tokens (Windows DPAPI / Credential Manager). Configuration and
/// workspace files only ever contain the opaque reference returned by <see cref="StoreAsync"/>.
/// </summary>
public interface ISecretStore
{
    /// <summary>Stores a secret and returns its reference. Reuses <paramref name="existingReference"/> when given.</summary>
    Task<string> StoreAsync(string secret, string? existingReference, CancellationToken cancellationToken);

    Task<string?> GetAsync(string reference, CancellationToken cancellationToken);

    Task DeleteAsync(string reference, CancellationToken cancellationToken);
}
