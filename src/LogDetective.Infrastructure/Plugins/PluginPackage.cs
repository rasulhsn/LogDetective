using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LogDetective.Infrastructure.Plugins;

/// <summary>
/// The files of one plugin, read once. Code is loaded from these bytes and not from the disk, so what runs is what the
/// fingerprint was calculated from, and the files can be replaced while the application runs.
/// </summary>
public sealed partial class PluginPackage
{
    private const int MaxFiles = 500;
    private const long MaxBytes = 200L * 1024 * 1024;

    private readonly Dictionary<string, byte[]> _files;

    private PluginPackage(string id, Dictionary<string, byte[]> files, string fingerprint) => (Id, _files, Fingerprint) = (id, files, fingerprint);

    public string Id { get; }

    public string Fingerprint { get; }

    /// <summary>Content of an assembly in the folder of the plugin, by its simple name.</summary>
    public byte[]? FindAssembly(string name) => _files.GetValueOrDefault(name + ".dll");

    /// <exception cref="InvalidDataException">The folder is not a usable plugin.</exception>
    public static PluginPackage Read(string folder)
    {
        var id = Path.GetFileName(folder);
        if (!IdRegex().IsMatch(id))
        {
            throw new InvalidDataException("The folder name must be the id of the plugin and contain a dot, for example 'Contoso.Logs'.");
        }

        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            if (file.LinkTarget is not null)
            {
                throw new InvalidDataException($"'{file.Name}' is a link. A plugin must contain its files.");
            }

            total += file.Length;
            if (files.Count == MaxFiles || total > MaxBytes)
            {
                throw new InvalidDataException($"The plugin has more than {MaxFiles} files or {MaxBytes / 1024 / 1024} MB.");
            }

            files.Add(Path.GetRelativePath(folder, file.FullName).Replace('\\', '/'), File.ReadAllBytes(file.FullName));
        }

        if (!files.ContainsKey(id + ".dll"))
        {
            throw new InvalidDataException($"The folder does not contain '{id}.dll'.");
        }

        return new PluginPackage(id, files, Hash(files));
    }

    private static string Hash(Dictionary<string, byte[]> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (name, content) in files.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
        {
            // Hashing hashes of a fixed length: a name can never be mistaken for content.
            hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant())));
            hash.AppendData(SHA256.HashData(content));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]*(\.[A-Za-z0-9]+)+$")]
    private static partial Regex IdRegex();
}
