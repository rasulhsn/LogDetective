using System.Security.Cryptography;
using LogDetective.Application.Remote;
using Renci.SshNet;
using Renci.SshNet.Common;
using SshNet.Agent;

namespace LogDetective.Infrastructure.Sftp;

/// <summary>Prepares the ways to log in that a profile asks for.</summary>
internal static class SftpAuthentication
{
    private static readonly TimeSpan AgentTimeout = TimeSpan.FromSeconds(5);

    public static async Task<AuthenticationMethod[]> CreateAsync(RemoteConnectionProfile profile, string? secret, CancellationToken cancellationToken) =>
        profile.Authentication switch
        {
            RemoteAuthentication.Password => Password(profile.UserName, secret ?? string.Empty),
            RemoteAuthentication.PrivateKey => [new PrivateKeyAuthenticationMethod(profile.UserName, await LoadKeyAsync(profile.PrivateKeyPath, secret, cancellationToken))],
            _ => [new PrivateKeyAuthenticationMethod(profile.UserName, await AgentKeysAsync(cancellationToken))],
        };

    /// <summary>Many servers ask for the password in a dialog ("keyboard-interactive") instead of accepting it directly, so both are offered.</summary>
    private static AuthenticationMethod[] Password(string userName, string password)
    {
        var dialog = new KeyboardInteractiveAuthenticationMethod(userName);
        var answered = false;
        dialog.AuthenticationPrompt += (_, e) =>
        {
            foreach (var prompt in e.Prompts)
            {
                // Only the first hidden question is the password. Anything else, such as a one-time code, is not answered with it.
                prompt.Response = answered || prompt.IsEchoed ? string.Empty : password;
                answered |= !prompt.IsEchoed;
            }
        };
        return [new PasswordAuthenticationMethod(userName, password), dialog];
    }

    private static async Task<PrivateKeyFile> LoadKeyAsync(string? path, string? passphrase, CancellationToken cancellationToken)
    {
        byte[] content;
        try
        {
            content = await File.ReadAllBytesAsync(path ?? string.Empty, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new RemoteException(RemoteErrorKind.KeyFileUnusable, "The private key file cannot be read. Check its path and permissions.", ex);
        }

        try
        {
            using var stream = new MemoryStream(content);
            return string.IsNullOrEmpty(passphrase) ? new PrivateKeyFile(stream) : new PrivateKeyFile(stream, passphrase);
        }
        catch (SshPassPhraseNullOrEmptyException ex)
        {
            throw new RemoteException(RemoteErrorKind.SecretMissing, "The private key is protected. Enter its passphrase.", ex);
        }
        catch (Exception ex) when (!string.IsNullOrEmpty(passphrase) && ex is SshException or CryptographicException or ArgumentException or InvalidOperationException)
        {
            throw new RemoteException(RemoteErrorKind.PassphraseWrong, "The private key cannot be opened with this passphrase.", ex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new RemoteException(RemoteErrorKind.KeyFileUnusable, "The file is not a private key in a supported format (OpenSSH, PEM, PuTTY).", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
        }
    }

    private static async Task<IPrivateKeySource[]> AgentKeysAsync(CancellationToken cancellationToken)
    {
        Exception? problem = null;
        foreach (var create in new Func<SshAgent>[] { () => new SshAgent(AgentTimeout), () => new Pageant(AgentTimeout) })
        {
            try
            {
                if (await create().RequestIdentitiesAsync(cancellationToken) is { Length: > 0 } keys)
                {
                    return [.. keys];
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                problem = ex;
            }
        }

        throw new RemoteException(RemoteErrorKind.AgentUnavailable,
            "No SSH agent with a key was found. Start the OpenSSH Authentication Agent service or Pageant and add a key to it.", problem);
    }
}
