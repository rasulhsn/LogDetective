using LogDetective.Application.Plugins;

namespace Sample.Plugin;

public sealed class SamplePlugin : ILogDetectivePlugin
{
    /// <summary>The folder name of the plugin; every id begins with it.</summary>
    internal const string Id = "Sample.Plugin";

    public string Name => "Sample plugin";

    public string Description => "Reads logfmt files, lists the processes of this computer and checks for missing heartbeats.";

    public int ContractVersion => PluginContract.Version;

    public void Register(IPluginRegistry registry)
    {
        registry.AddParsers(new LogfmtParserProvider());
        registry.AddConnector(new ProcessConnector());
        registry.AddDetector(new HeartbeatDetector());
    }
}
