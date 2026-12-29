using LogDetective.Application.Common;

namespace LogDetective.Application.Remote;

public enum RemoteErrorKind
{
    Unknown = 0,
    HostNotFound,
    Unreachable,
    Timeout,
    ConnectionLost,
    HostKeyUnknown,
    HostKeyChanged,
    AuthenticationFailed,
    SecretMissing,
    KeyFileUnusable,
    PassphraseWrong,
    AgentUnavailable,
    SftpUnavailable,
    PermissionDenied,
    NotFound,

    /// <summary>The file is no longer the one that was being read, so reading cannot continue where it stopped.</summary>
    FileChanged,
    Configuration,
}

/// <summary>
/// A failure of a remote operation in plain words. Messages are written here and never copied from the server's or the
/// library's text about credentials, so they are safe to show and to log.
/// </summary>
public sealed class RemoteException(RemoteErrorKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public RemoteErrorKind Kind { get; } = kind;

    /// <summary>Set for <see cref="RemoteErrorKind.HostKeyUnknown"/> and <see cref="RemoteErrorKind.HostKeyChanged"/>.</summary>
    public HostKeyReview? HostKey { get; init; }

    /// <summary>True when the same call can succeed later without the user changing anything.</summary>
    public bool IsTemporary => Kind is RemoteErrorKind.Unreachable or RemoteErrorKind.Timeout or RemoteErrorKind.ConnectionLost or RemoteErrorKind.HostNotFound;

    public SourceErrorCategory Category => Kind switch
    {
        RemoteErrorKind.HostNotFound or RemoteErrorKind.Unreachable or RemoteErrorKind.ConnectionLost or RemoteErrorKind.SftpUnavailable => SourceErrorCategory.Connection,
        RemoteErrorKind.Timeout => SourceErrorCategory.Timeout,
        RemoteErrorKind.HostKeyUnknown or RemoteErrorKind.HostKeyChanged or RemoteErrorKind.AuthenticationFailed or RemoteErrorKind.SecretMissing or
            RemoteErrorKind.KeyFileUnusable or RemoteErrorKind.PassphraseWrong or RemoteErrorKind.AgentUnavailable => SourceErrorCategory.Authentication,
        RemoteErrorKind.PermissionDenied => SourceErrorCategory.Authorization,
        RemoteErrorKind.NotFound or RemoteErrorKind.FileChanged => SourceErrorCategory.SourceUnavailable,
        RemoteErrorKind.Configuration => SourceErrorCategory.Configuration,
        _ => SourceErrorCategory.Unknown,
    };

    public LogSourceException ToSourceException() => new(Category, Message, IsTemporary || Kind == RemoteErrorKind.FileChanged, this);
}
