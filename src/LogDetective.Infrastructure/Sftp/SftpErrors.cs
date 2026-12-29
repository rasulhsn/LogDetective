using System.Net.Sockets;
using LogDetective.Application.Remote;
using Renci.SshNet.Common;

namespace LogDetective.Infrastructure.Sftp;

/// <summary>Turns what the SSH library throws into a kind the application can act on and a text a person can act on.</summary>
internal static class SftpErrors
{
    public static async Task<T> RunAsync<T>(Func<Task<T>> operation, string? path, CancellationToken cancellationToken)
    {
        try
        {
            return await operation();
        }
        catch (Exception ex) when (Translate(ex, path, cancellationToken) is { } translated)
        {
            throw translated;
        }
    }

    /// <summary>Null for errors that are not about the connection, such as a cancellation the caller asked for.</summary>
    public static RemoteException? Translate(Exception exception, string? path, CancellationToken cancellationToken) => exception switch
    {
        RemoteException => null,
        OperationCanceledException when cancellationToken.IsCancellationRequested => null,
        SftpPermissionDeniedException => new(RemoteErrorKind.PermissionDenied, "The account has no permission to read this.", exception),
        SftpPathNotFoundException => new(RemoteErrorKind.NotFound, $"{path ?? "The path"} does not exist on the server.", exception),
        SshOperationTimeoutException or TimeoutException or OperationCanceledException => new(RemoteErrorKind.Timeout, "The server did not answer in time.", exception),
        SshAuthenticationException => new(RemoteErrorKind.AuthenticationFailed, "The server refused the user name, password or key.", exception),
        SftpException sftp => new(RemoteErrorKind.Unknown, $"The server could not do this ({sftp.StatusCode}).", exception),
        SshConnectionException or SocketException or IOException or ObjectDisposedException =>
            new(RemoteErrorKind.ConnectionLost, "The connection to the server was lost.", exception),
        SshException => new(RemoteErrorKind.ConnectionLost, "The SSH connection failed.", exception),
        _ => null,
    };

    /// <summary>The same for the time until the connection exists, when a network error means something else.</summary>
    public static RemoteException? TranslateConnecting(Exception exception, RemoteConnectionProfile profile, CancellationToken cancellationToken) => exception switch
    {
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain } =>
            new(RemoteErrorKind.HostNotFound, $"The name {profile.Host} is not known. Check the host name and your network or VPN.", exception),
        SocketException { SocketErrorCode: SocketError.TimedOut } or SshOperationTimeoutException or TimeoutException =>
            new(RemoteErrorKind.Timeout, $"{profile.Host} did not answer within {profile.ConnectTimeout.TotalSeconds:0} seconds.", exception),
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } =>
            new(RemoteErrorKind.Unreachable, $"{profile.Host} refuses connections on port {profile.Port}. Check the port and that the SSH service runs.", exception),
        SocketException => new(RemoteErrorKind.Unreachable, $"{profile.Host} cannot be reached on port {profile.Port}.", exception),
        SshConnectionException => new(RemoteErrorKind.Unreachable, $"{profile.Host} ended the connection before it was ready. Check that port {profile.Port} is an SSH service.", exception),
        SshAuthenticationException => new(RemoteErrorKind.AuthenticationFailed, Refused(profile.Authentication), exception),
        SshException => new(RemoteErrorKind.SftpUnavailable, "The server accepted the login but does not offer SFTP to this account.", exception),
        _ => Translate(exception, null, cancellationToken),
    };

    private static string Refused(RemoteAuthentication authentication) => authentication switch
    {
        RemoteAuthentication.Password => "The server refused the user name or password.",
        RemoteAuthentication.PrivateKey => "The server refused the private key for this user.",
        _ => "The server refused every key of the SSH agent for this user.",
    };
}
