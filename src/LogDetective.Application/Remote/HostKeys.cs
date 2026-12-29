namespace LogDetective.Application.Remote;

/// <summary>The public key with which a server proves who it is.</summary>
/// <param name="Algorithm">For example ssh-ed25519.</param>
/// <param name="Fingerprint">SHA-256 fingerprint in the form OpenSSH prints: <c>SHA256:…</c>.</param>
/// <param name="KeyBits">Length of the key.</param>
/// <param name="Key">The complete public key. It is compared as a whole; the fingerprint is for people.</param>
public sealed record HostKey(string Algorithm, string Fingerprint, int KeyBits, byte[] Key)
{
    public bool IsSameAs(HostKey other) => Key.AsSpan().SequenceEqual(other.Key);
}

public sealed record TrustedHost(string Host, int Port, HostKey Key, DateTimeOffset TrustedAt);

/// <summary>
/// The servers the user has confirmed. The store protects its entries against changes made outside the application, and an
/// entry it cannot verify is reported as <see cref="TrustedHostRecord.IsDamaged"/> instead of being treated as unknown.
/// </summary>
public interface ITrustedHostStore
{
    Task<TrustedHostRecord?> FindAsync(string host, int port, CancellationToken cancellationToken);

    Task<IReadOnlyList<TrustedHostRecord>> GetAllAsync(CancellationToken cancellationToken);

    Task TrustAsync(TrustedHost host, CancellationToken cancellationToken);

    Task RemoveAsync(string host, int port, CancellationToken cancellationToken);
}

/// <param name="Trusted">Null when the entry is damaged.</param>
public sealed record TrustedHostRecord(string Host, int Port, TrustedHost? Trusted)
{
    public bool IsDamaged => Trusted is null;
}

public enum HostKeyVerdict
{
    Trusted = 0,

    /// <summary>The user has never confirmed this server.</summary>
    Unknown = 1,

    /// <summary>The server shows another key than the one the user confirmed.</summary>
    Changed = 2,
}

/// <summary>What the user has to decide before a connection to this server is possible.</summary>
public sealed record HostKeyReview(string Host, int Port, HostKey Offered, TrustedHost? Previous, HostKeyVerdict Verdict);

public static class HostKeyCheck
{
    /// <summary>There is no verdict that accepts a key on its own: everything except an identical, confirmed key needs the user.</summary>
    public static HostKeyReview Review(string host, int port, HostKey offered, TrustedHostRecord? known) => new(host, port, offered, known?.Trusted,
        known is null ? HostKeyVerdict.Unknown : known.Trusted is { } trusted && trusted.Key.IsSameAs(offered) ? HostKeyVerdict.Trusted : HostKeyVerdict.Changed);
}
