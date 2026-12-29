using LogDetective.Application.Abstractions;

namespace LogDetective.Infrastructure.Storage;

/// <summary>
/// User data locations (section 24.3). Application binaries stay in the install directory; workspace data,
/// diagnostics and indexes live under the user's local application data, so updates never overwrite them.
/// </summary>
public sealed class AppPaths : IDataLocations
{
    public AppPaths(string? dataDirectory = null)
    {
        DataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogDetective")
            : Environment.ExpandEnvironmentVariables(dataDirectory);
    }

    public string DataDirectory { get; }

    public string DatabasePath => Path.Combine(DataDirectory, "logdetective.db");

    public string LogsDirectory => Path.Combine(DataDirectory, "logs");

    public string IndexDirectory => Path.Combine(DataDirectory, "index");

    /// <summary>Parts of remote files, kept when a source uses the cache.</summary>
    public string RemoteCacheDirectory => Path.Combine(DataDirectory, "remote-cache");

    public string PluginsDirectory => Path.Combine(DataDirectory, "plugins");

    /// <summary>Which plugins the user allowed, with the fingerprint of their files.</summary>
    public string PluginApprovalsPath => Path.Combine(DataDirectory, "plugins.json");

    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }
}
