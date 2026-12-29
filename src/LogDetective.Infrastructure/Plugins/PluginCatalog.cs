using System.Reflection;
using System.Text.Json;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Detection;
using LogDetective.Application.Plugins;
using LogDetective.Application.Quality;
using LogDetective.Application.Sources;
using LogDetective.Domain.Sources;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Plugins;

/// <summary>
/// Finds plugins (one folder each) and loads the ones the user allowed. A plugin is ordinary .NET code with the rights of
/// the user, not a sandbox: that is why nothing is loaded without permission, and why the permission is bound to the
/// exact content of the files. One faulty plugin never prevents the application or another plugin from starting.
/// </summary>
public sealed class PluginCatalog : IPluginCatalog
{
    private readonly string _approvalPath;
    private readonly ILogger _logger;
    private readonly Dictionary<string, string> _approved;
    private readonly List<PluginInfo> _plugins = [];
    private readonly List<ILogSourceConnector> _connectors = [];
    private readonly List<IDetector> _detectors = [];
    private readonly List<IRecordParserProvider> _parsers = [];
    private readonly List<ILogQualityRule> _qualityRules = [];

    private PluginCatalog(string directory, string approvalPath, ILogger logger)
    {
        (Directory, _approvalPath, _logger) = (directory, approvalPath, logger);
        _approved = ReadApprovals();
    }

    public string Directory { get; }

    public IReadOnlyList<PluginInfo> Plugins => _plugins;

    public IReadOnlyList<ILogSourceConnector> Connectors => _connectors;

    public IReadOnlyList<IDetector> Detectors => _detectors;

    public IReadOnlyList<IRecordParserProvider> Parsers => _parsers;

    public IReadOnlyList<ILogQualityRule> QualityRules => _qualityRules;

    internal SecretReader Secrets { get; } = new();

    public static PluginCatalog Load(string directory, string approvalPath, ILogger logger)
    {
        var catalog = new PluginCatalog(directory, approvalPath, logger);
        if (!System.IO.Directory.Exists(directory))
        {
            return catalog;
        }

        foreach (var folder in System.IO.Directory.EnumerateDirectories(directory).Order(StringComparer.OrdinalIgnoreCase))
        {
            catalog._plugins.Add(catalog.Load(folder));
        }

        return catalog;
    }

    public void Approve(string id) => Decide(id, p => _approved[p.Id] = p.Fingerprint, p => p.Status == PluginStatus.RemovedAtNextStart ? PluginStatus.Loaded : PluginStatus.ApprovedForNextStart);

    public void Revoke(string id) => Decide(id, p => _approved.Remove(p.Id), p => p.Status == PluginStatus.Loaded ? PluginStatus.RemovedAtNextStart : PluginStatus.NeedsApproval);

    private void Decide(string id, Action<PluginInfo> change, Func<PluginInfo, PluginStatus> status)
    {
        var index = _plugins.FindIndex(p => p.Id == id);
        if (index < 0 || _plugins[index].Fingerprint.Length == 0)
        {
            return;
        }

        change(_plugins[index]);
        var temporary = _approvalPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_approved, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, _approvalPath, overwrite: true);
        _plugins[index] = _plugins[index] with { Status = status(_plugins[index]) };
    }

    private Dictionary<string, string> ReadApprovals()
    {
        try
        {
            if (File.Exists(_approvalPath))
            {
                return new(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_approvalPath)) ?? [], StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The safe reading of a damaged file is that nothing is allowed.
            _logger.LogWarning(ex, "The list of allowed plugins cannot be read; every plugin has to be allowed again");
        }

        return new(StringComparer.OrdinalIgnoreCase);
    }

    private PluginInfo Load(string folder)
    {
        var info = new PluginInfo(Path.GetFileName(folder), Path.GetFileName(folder), string.Empty, PluginStatus.Failed, null, string.Empty, []);
        try
        {
            var package = PluginPackage.Read(folder);
            info = info with { Fingerprint = package.Fingerprint };
            if (!_approved.TryGetValue(package.Id, out var allowed))
            {
                return info with { Status = PluginStatus.NeedsApproval };
            }

            if (allowed != package.Fingerprint)
            {
                return info with { Status = PluginStatus.Changed };
            }

            var plugin = Create(new PluginLoadContext(package).LoadEntry());
            info = info with { Name = plugin.Name, Description = plugin.Description };
            if (plugin.ContractVersion != PluginContract.Version)
            {
                throw new InvalidDataException($"The plugin was made for version {plugin.ContractVersion} of the plugin contracts; this application has version {PluginContract.Version}.");
            }

            var registry = new Registry(package.Id, _logger, Secrets);
            plugin.Register(registry);
            registry.Close();

            // Only now: a plugin that fails halfway adds nothing.
            _connectors.AddRange(registry.Connectors);
            _detectors.AddRange(registry.Detectors);
            _parsers.AddRange(registry.Parsers);
            _qualityRules.AddRange(registry.QualityRules);
            _logger.LogInformation("Plugin {Plugin} loaded ({Fingerprint})", package.Id, package.Fingerprint);
            return info with { Status = PluginStatus.Loaded, Contributions = registry.Contributions };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Plugin {Plugin} was not loaded", info.Id);
            var cause = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
            return info with { Status = PluginStatus.Failed, Problem = SensitiveDataDetector.Mask(cause.Message) };
        }
    }

    private static ILogDetectivePlugin Create(Assembly assembly)
    {
        var types = assembly.GetExportedTypes().Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(ILogDetectivePlugin))).ToList();
        return types.Count == 1
            ? (ILogDetectivePlugin)Activator.CreateInstance(types[0])!
            : throw new InvalidDataException($"The assembly must have exactly one public class that implements {nameof(ILogDetectivePlugin)}; it has {types.Count}.");
    }

    /// <summary>Gets the store when the application is complete; plugins are created before it.</summary>
    internal sealed class SecretReader : ISecretReader
    {
        public ISecretStore? Store { get; set; }

        public Task<string?> GetAsync(string reference, CancellationToken cancellationToken) =>
            (Store ?? throw new InvalidOperationException("Passwords can be read only while a source is used.")).GetAsync(reference, cancellationToken);
    }

    private sealed class Registry(string pluginId, ILogger logger, ISecretReader secrets) : IPluginRegistry
    {
        private readonly HashSet<string> _ids = new(StringComparer.OrdinalIgnoreCase);
        private bool _closed;

        public List<ILogSourceConnector> Connectors { get; } = [];

        public List<IDetector> Detectors { get; } = [];

        public List<IRecordParserProvider> Parsers { get; } = [];

        public List<ILogQualityRule> QualityRules { get; } = [];

        public List<string> Contributions { get; } = [];

        public ILogger Logger => logger;

        public ISecretReader Secrets => secrets;

        public void Close() => _closed = true;

        public void AddConnector(ILogSourceConnector connector)
        {
            Check("connector", connector.ProviderId);
            if (connector.SourceType != LogSourceType.Plugin)
            {
                throw new InvalidDataException($"The source type of connector '{connector.ProviderId}' must be {nameof(LogSourceType.Plugin)}.");
            }

            // Read once here, so a connector that cannot describe itself fails now and not on the pages that list it.
            _ = connector.Capabilities;
            _ = (connector as IConfigurableConnector)?.Settings;
            Contributions.Add("Source type: " + connector.DisplayName);
            Connectors.Add(connector);
        }

        public void AddDetector(IDetector detector)
        {
            Check("detector", detector.Id);
            _ = new DetectorValues(detector, null);
            Contributions.Add("Check: " + detector.Name);
            Detectors.Add(detector);
        }

        public void AddParsers(IRecordParserProvider provider)
        {
            foreach (var parser in provider.Available)
            {
                Check("parser", parser.Id);
                Contributions.Add("Log format: " + parser.DisplayName);
            }

            Parsers.Add(new OwnParsers(pluginId, provider));
        }

        public void AddQualityRule(ILogQualityRule rule)
        {
            Check("quality rule", rule.Info.Id);
            _ = new DetectorValues(rule.Info.AllSettings, null);
            Contributions.Add("Log quality rule: " + rule.Info.Title);
            QualityRules.Add(rule);
        }

        private void Check(string kind, string id)
        {
            if (_closed)
            {
                throw new InvalidOperationException("A plugin can add features only while it is registered.");
            }

            if (!id.StartsWith(pluginId + ".", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"The id of the {kind} '{id}' must begin with '{pluginId}.'.");
            }

            if (!_ids.Add(kind + ":" + id))
            {
                throw new InvalidDataException($"The {kind} '{id}' is added twice.");
            }
        }
    }

    /// <summary>Asks a plugin only for its own parsers.</summary>
    private sealed class OwnParsers(string pluginId, IRecordParserProvider provider) : IRecordParserProvider
    {
        public IReadOnlyList<ParserDescriptor> Available => provider.Available;

        public IRecordParser? TryCreate(ParserRequest request) =>
            request.Format.ParserId.StartsWith(pluginId + ".", StringComparison.OrdinalIgnoreCase) ? provider.TryCreate(request) : null;
    }
}
