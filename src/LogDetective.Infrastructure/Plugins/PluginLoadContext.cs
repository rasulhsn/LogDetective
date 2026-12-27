using System.Reflection;
using System.Runtime.Loader;

namespace LogDetective.Infrastructure.Plugins;

/// <summary>
/// Loads the assemblies of one plugin, so plugins can use different versions of the same library. The contracts and the
/// Microsoft.Extensions abstractions they use come from the application; otherwise their types would not match.
/// </summary>
internal sealed class PluginLoadContext(PluginPackage package) : AssemblyLoadContext("plugin:" + package.Id)
{
    public Assembly LoadEntry() => Load(package.Id) ?? throw new InvalidDataException("The assembly of the plugin is missing.");

    protected override Assembly? Load(AssemblyName assemblyName) =>
        assemblyName.Name is not { } name || IsShared(name) ? null : Load(name);

    private Assembly? Load(string name) => package.FindAssembly(name) is { } content ? LoadFromStream(new MemoryStream(content, writable: false)) : null;

    private static bool IsShared(string name) =>
        name.Equals("LogDetective", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("LogDetective.", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Microsoft.Extensions.", StringComparison.OrdinalIgnoreCase);
}
