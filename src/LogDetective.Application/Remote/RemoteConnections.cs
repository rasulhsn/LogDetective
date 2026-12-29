using System.Collections.Concurrent;
using LogDetective.Application.Abstractions;

namespace LogDetective.Application.Remote;

/// <summary>Where the profiles of this computer are kept, with the places the user visited on each server.</summary>
public interface IRemoteProfileStore
{
    Task<IReadOnlyList<RemoteConnectionProfile>> GetAllAsync(CancellationToken cancellationToken);

    Task<RemoteConnectionProfile?> GetAsync(string id, CancellationToken cancellationToken);

    Task SaveAsync(RemoteConnectionProfile profile, CancellationToken cancellationToken);

    /// <summary>Also deletes the profile's favourites and recent locations.</summary>
    Task DeleteAsync(string id, CancellationToken cancellationToken);

    /// <summary>Favourites by name, then recent locations with the latest first.</summary>
    Task<IReadOnlyList<RemoteLocation>> GetLocationsAsync(string profileId, CancellationToken cancellationToken);

    Task SetFavouriteAsync(string profileId, string path, bool favourite, CancellationToken cancellationToken);

    Task AddRecentAsync(string profileId, string path, CancellationToken cancellationToken);
}

public sealed record RemoteLocation(string Path, bool IsFavourite, DateTimeOffset VisitedAt);

/// <summary>
/// The connections the user has set up: saving them, their secrets, and the servers they trust. Secrets go to the protected
/// store when the user wants to keep them, otherwise they stay in memory until the application ends.
/// </summary>
public sealed class RemoteConnections(IRemoteProfileStore profiles, ISecretStore secrets, ITrustedHostStore hosts, IRemoteGateway gateway, TimeProvider time)
{
    private readonly ConcurrentDictionary<string, string> _sessionSecrets = new(StringComparer.Ordinal);

    /// <summary>A profile was changed or deleted, so connections made with it are out of date.</summary>
    public event Action<string>? ProfileChanged;

    public Task<IReadOnlyList<RemoteConnectionProfile>> GetProfilesAsync(CancellationToken cancellationToken) => profiles.GetAllAsync(cancellationToken);

    public Task<RemoteConnectionProfile?> GetProfileAsync(string id, CancellationToken cancellationToken) => profiles.GetAsync(id, cancellationToken);

    /// <param name="secret">The newly entered password or passphrase. Null leaves the known one as it is.</param>
    /// <param name="keepSecret">True stores the secret protected; false forgets a stored one and uses it only until the application ends.</param>
    public async Task<RemoteConnectionProfile> SaveAsync(RemoteConnectionProfile profile, string? secret, bool keepSecret, CancellationToken cancellationToken)
    {
        if (profile.Validate() is { Count: > 0 } errors)
        {
            throw new RemoteException(RemoteErrorKind.Configuration, string.Join(" ", errors));
        }

        // An earlier secret is only moved when none was entered now, for example when just the check box was changed.
        secret ??= keepSecret == (profile.SecretReference is not null) ? null : await FindSecretAsync(profile, cancellationToken);
        if (profile.Authentication == RemoteAuthentication.Agent)
        {
            (secret, keepSecret) = (null, false);
        }

        if (!keepSecret && profile.SecretReference is { } stored)
        {
            await secrets.DeleteAsync(stored, cancellationToken);
            profile = profile with { SecretReference = null };
        }

        if (secret is not null)
        {
            if (keepSecret)
            {
                profile = profile with { SecretReference = await secrets.StoreAsync(secret, profile.SecretReference, cancellationToken) };
                _sessionSecrets.TryRemove(profile.Id, out _);
            }
            else
            {
                _sessionSecrets[profile.Id] = secret;
            }
        }

        await profiles.SaveAsync(profile, cancellationToken);
        ProfileChanged?.Invoke(profile.Id);
        return profile;
    }

    public async Task<RemoteConnectionProfile> DuplicateAsync(RemoteConnectionProfile profile, string name, CancellationToken cancellationToken)
    {
        var copy = profile.Duplicate(name, time.GetUtcNow());
        await profiles.SaveAsync(copy, cancellationToken);
        return copy;
    }

    public async Task DeleteAsync(RemoteConnectionProfile profile, CancellationToken cancellationToken)
    {
        if (profile.SecretReference is { } reference)
        {
            await secrets.DeleteAsync(reference, cancellationToken);
        }

        _sessionSecrets.TryRemove(profile.Id, out _);
        await profiles.DeleteAsync(profile.Id, cancellationToken);
        ProfileChanged?.Invoke(profile.Id);
    }

    public async Task<IRemoteFileSystem> ConnectAsync(string profileId, CancellationToken cancellationToken)
    {
        var profile = await profiles.GetAsync(profileId, cancellationToken) ??
                      throw new RemoteException(RemoteErrorKind.Configuration, "The connection of this source does not exist on this computer. Edit the source and choose one.");
        return await ConnectAsync(profile, null, cancellationToken);
    }

    /// <summary>Connects with a profile that may not be saved yet.</summary>
    /// <param name="secret">Used instead of the known secret when given.</param>
    public async Task<IRemoteFileSystem> ConnectAsync(RemoteConnectionProfile profile, string? secret, CancellationToken cancellationToken)
    {
        secret ??= await FindSecretAsync(profile, cancellationToken);
        if (secret is null && profile.Authentication == RemoteAuthentication.Password)
        {
            throw new RemoteException(RemoteErrorKind.SecretMissing, $"The password for {profile.Address} is not saved. Open the source and enter it.");
        }

        return await gateway.ConnectAsync(profile, secret, cancellationToken);
    }

    /// <summary>Records the user's decision to trust the key that <paramref name="review"/> shows, replacing an earlier one.</summary>
    public Task TrustAsync(HostKeyReview review, CancellationToken cancellationToken) =>
        hosts.TrustAsync(new TrustedHost(review.Host, review.Port, review.Offered, time.GetUtcNow()), cancellationToken);

    public Task<IReadOnlyList<TrustedHostRecord>> GetTrustedHostsAsync(CancellationToken cancellationToken) => hosts.GetAllAsync(cancellationToken);

    public Task ForgetHostAsync(TrustedHostRecord host, CancellationToken cancellationToken) => hosts.RemoveAsync(host.Host, host.Port, cancellationToken);

    public bool HasSecret(RemoteConnectionProfile profile) => profile.SecretReference is not null || _sessionSecrets.ContainsKey(profile.Id);

    private async Task<string?> FindSecretAsync(RemoteConnectionProfile profile, CancellationToken cancellationToken) =>
        _sessionSecrets.TryGetValue(profile.Id, out var secret) ? secret
        : profile.SecretReference is { } reference ? await secrets.GetAsync(reference, cancellationToken) : null;
}
