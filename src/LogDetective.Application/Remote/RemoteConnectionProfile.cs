namespace LogDetective.Application.Remote;

public enum RemoteAuthentication
{
    Password = 0,
    PrivateKey = 1,

    /// <summary>A key that a running SSH agent holds (OpenSSH agent or Pageant). The key never reaches this application.</summary>
    Agent = 2,
}

/// <summary>How a lost connection is made again: the pause doubles after every failed attempt, up to a limit.</summary>
public sealed record ReconnectSettings
{
    /// <summary>0 switches reconnecting off.</summary>
    public int MaxAttempts { get; init; } = 10;

    public TimeSpan FirstDelay { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// How to reach one server. Profiles belong to this computer, not to a workspace: a workspace refers to a profile by its
/// id, so sharing a workspace never shares the way into a server. Secrets are not part of a profile either;
/// <see cref="SecretReference"/> points to an entry in the protected secret store.
/// </summary>
public sealed record RemoteConnectionProfile
{
    public const int DefaultPort = 22;

    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string Host { get; init; }

    public int Port { get; init; } = DefaultPort;

    public required string UserName { get; init; }

    public RemoteAuthentication Authentication { get; init; }

    public string? PrivateKeyPath { get; init; }

    /// <summary>Where browsing starts. Empty means the directory the server chooses.</summary>
    public string? InitialDirectory { get; init; }

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Time between keep-alive messages. Zero sends none.</summary>
    public TimeSpan KeepAlive { get; init; } = TimeSpan.FromSeconds(30);

    public ReconnectSettings Reconnect { get; init; } = new();

    /// <summary>The password, or the passphrase of the private key. Null when the user chose not to keep it.</summary>
    public string? SecretReference { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public string Address => Port == DefaultPort ? $"{UserName}@{Host}" : $"{UserName}@{Host}:{Port}";

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>A copy under a new name. As with sources, the secret is not copied and has to be entered again.</summary>
    public RemoteConnectionProfile Duplicate(string name, DateTimeOffset now) => this with { Id = NewId(), Name = name, SecretReference = null, CreatedAt = now };

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("Enter a name for the connection.");
        }

        if (string.IsNullOrWhiteSpace(Host) || Uri.CheckHostName(Host.Trim('[', ']')) == UriHostNameType.Unknown)
        {
            errors.Add("Enter a host name or an IP address.");
        }

        if (Port is < 1 or > 65535)
        {
            errors.Add("The port must be between 1 and 65535.");
        }

        if (string.IsNullOrWhiteSpace(UserName))
        {
            errors.Add("Enter a user name.");
        }

        if (Authentication == RemoteAuthentication.PrivateKey && string.IsNullOrWhiteSpace(PrivateKeyPath))
        {
            errors.Add("Choose a private key file.");
        }

        if (ConnectTimeout < TimeSpan.FromSeconds(1) || ConnectTimeout > TimeSpan.FromMinutes(5))
        {
            errors.Add("The connection timeout must be between 1 second and 5 minutes.");
        }

        if (KeepAlive < TimeSpan.Zero || KeepAlive > TimeSpan.FromHours(1))
        {
            errors.Add("The keep-alive interval must be between 0 seconds and 1 hour.");
        }

        if (Reconnect.MaxAttempts is < 0 or > 1000 || Reconnect.FirstDelay <= TimeSpan.Zero || Reconnect.MaxDelay < Reconnect.FirstDelay)
        {
            errors.Add("Reconnecting needs 0 to 1000 attempts and a longest pause that is not shorter than the first one.");
        }

        return errors;
    }
}
