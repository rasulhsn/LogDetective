using LogDetective.Application.Abstractions;
using LogDetective.Application.Detection;
using LogDetective.Application.Parsing;
using LogDetective.Application.Quality;
using Microsoft.Extensions.Logging;

namespace LogDetective.Application.Plugins;

public static class PluginContract
{
    /// <summary>Raised when a change in the contracts breaks existing plugins.</summary>
    public const int Version = 1;
}

/// <summary>
/// Entry point of a plugin. The assembly has exactly one public class that implements it, with a constructor without
/// parameters.
/// </summary>
public interface ILogDetectivePlugin
{
    string Name { get; }

    string Description { get; }

    /// <summary>Return <see cref="PluginContract.Version"/>; the compiler stores the version the plugin was built for.</summary>
    int ContractVersion { get; }

    /// <summary>Called once when the application starts. Do no slow work here.</summary>
    void Register(IPluginRegistry registry);
}

/// <summary>
/// Receives what a plugin adds. Every id must begin with the id of the plugin followed by a dot, so plugins can collide
/// neither with each other nor with the built-in features.
/// </summary>
public interface IPluginRegistry
{
    ILogger Logger { get; }

    /// <summary>Reads the password or token that the user entered for a source. Available as soon as the source is used.</summary>
    ISecretReader Secrets { get; }

    void AddConnector(ILogSourceConnector connector);

    void AddDetector(IDetector detector);

    void AddParsers(IRecordParserProvider provider);

    /// <summary>Adds a check to the log quality analysis. Profiles can switch it off and change its settings like any other.</summary>
    void AddQualityRule(ILogQualityRule rule);
}

public interface ISecretReader
{
    Task<string?> GetAsync(string reference, CancellationToken cancellationToken);
}

public enum PluginStatus
{
    Loaded = 0,

    /// <summary>The user has not allowed the plugin yet. None of its code has run.</summary>
    NeedsApproval = 1,

    /// <summary>The files are not the ones the user allowed. None of their code has run.</summary>
    Changed = 2,
    Failed = 3,
    ApprovedForNextStart = 4,
    RemovedAtNextStart = 5,
}

/// <param name="Fingerprint">SHA-256 over the names and contents of all files.</param>
/// <param name="Contributions">What the plugin added, in the words of the user interface.</param>
public sealed record PluginInfo(string Id, string Name, string Description, PluginStatus Status, string? Problem, string Fingerprint, IReadOnlyList<string> Contributions);

/// <summary>The installed plugins and the user's decision about each one.</summary>
public interface IPluginCatalog
{
    string Directory { get; }

    IReadOnlyList<PluginInfo> Plugins { get; }

    /// <summary>Allows exactly the files that were found when the application started. They are loaded at the next start.</summary>
    void Approve(string id);

    /// <summary>Withdraws the permission from the next start on.</summary>
    void Revoke(string id);
}
