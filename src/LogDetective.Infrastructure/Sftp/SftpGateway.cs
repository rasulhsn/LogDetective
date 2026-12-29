using System.Buffers.Binary;
using System.Text;
using LogDetective.Application.Remote;
using Microsoft.Extensions.Logging;
using Renci.SshNet;

namespace LogDetective.Infrastructure.Sftp;

/// <summary>
/// Connects with SSH.NET. The library accepts every server unless it is told otherwise, so the check of the host key is the
/// one thing here that must never be skipped: the key is refused first and only accepted when it equals the confirmed one.
/// </summary>
public sealed class SftpGateway(ITrustedHostStore hosts, RemoteOptions options, ILogger<SftpGateway> logger) : IRemoteGateway
{
    public async Task<IRemoteFileSystem> ConnectAsync(RemoteConnectionProfile profile, string? secret, CancellationToken cancellationToken)
    {
        var host = profile.Host.Trim().Trim('[', ']');
        var known = await hosts.FindAsync(host, profile.Port, cancellationToken);
        var information = new ConnectionInfo(host, profile.Port, profile.UserName, await SftpAuthentication.CreateAsync(profile, secret, cancellationToken))
        {
            Timeout = profile.ConnectTimeout,
        };
        PreferKnownKey(information, known?.Trusted?.Key.Algorithm);

        var client = new SftpClient(information) { OperationTimeout = options.OperationTimeout };
        client.KeepAliveInterval = profile.KeepAlive > TimeSpan.Zero ? profile.KeepAlive : Timeout.InfiniteTimeSpan;
        HostKeyReview? review = null;
        client.HostKeyReceived += (_, e) =>
        {
            e.CanTrust = false;
            var offered = new HostKey(AlgorithmOf(e.HostKey), "SHA256:" + e.FingerPrintSHA256.TrimEnd('='), e.KeyLength, e.HostKey);
            review = HostKeyCheck.Review(host, profile.Port, offered, known);
            e.CanTrust = review.Verdict == HostKeyVerdict.Trusted;
        };

        try
        {
            await client.ConnectAsync(cancellationToken);
            logger.LogInformation("Connected to an SFTP server (protocol {Version})", client.ProtocolVersion);
            return new SftpFileSystem(client);
        }
        catch (Exception ex)
        {
            client.Dispose();
            if (review is { Verdict: not HostKeyVerdict.Trusted })
            {
                throw Refused(review);
            }

            if (SftpErrors.TranslateConnecting(ex, profile, cancellationToken) is { } translated)
            {
                logger.LogWarning("An SFTP connection failed ({Kind})", translated.Kind);
                throw translated;
            }

            throw;
        }
    }

    private static RemoteException Refused(HostKeyReview review) => review.Verdict == HostKeyVerdict.Unknown
        ? new RemoteException(RemoteErrorKind.HostKeyUnknown, $"{review.Host} has not been confirmed yet. Compare its fingerprint and trust it before connecting.") { HostKey = review }
        : new RemoteException(RemoteErrorKind.HostKeyChanged,
            $"The identity of {review.Host} has changed. The server may have been set up again, or somebody may be intercepting the connection. Review it before connecting.") { HostKey = review };

    /// <summary>
    /// A server can have several keys. Asking for the confirmed kind first avoids a false alarm when it would rather show
    /// another one. Host certificates are not used, because nothing here could check who issued them.
    /// </summary>
    private static void PreferKnownKey(ConnectionInfo information, string? algorithm)
    {
        var algorithms = information.HostKeyAlgorithms;
        foreach (var certificate in algorithms.Keys.Where(k => k.Contains("-cert-", StringComparison.Ordinal)).ToList())
        {
            algorithms.Remove(certificate);
        }

        string[] preferred = algorithm switch
        {
            null => [],
            "ssh-rsa" => ["ssh-rsa", "rsa-sha2-256", "rsa-sha2-512"],
            _ => [algorithm],
        };
        foreach (var name in preferred)
        {
            if (algorithms.TryGetValue(name, out var create))
            {
                algorithms.Remove(name);
                algorithms.Insert(0, name, create);
            }
        }
    }

    /// <summary>The kind of key as the key itself says it. For RSA the negotiated name is only the signature method.</summary>
    private static string AlgorithmOf(byte[] key)
    {
        var length = key.Length < 4 ? 0 : BinaryPrimitives.ReadInt32BigEndian(key);
        return length > 0 && length <= key.Length - 4 ? Encoding.ASCII.GetString(key, 4, length) : "unknown";
    }
}
