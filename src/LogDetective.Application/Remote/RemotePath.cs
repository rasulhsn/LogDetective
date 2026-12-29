namespace LogDetective.Application.Remote;

/// <summary>Paths on a server: always with '/', compared exactly, independent of the rules of this computer.</summary>
public static class RemotePath
{
    public const string Root = "/";

    public static string Combine(string directory, string name) => name.StartsWith('/') ? Normalize(name) : Normalize(directory + "/" + name);

    /// <summary>Removes empty, "." and ".." parts. A path never climbs above the root.</summary>
    public static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            else if (part != ".")
            {
                parts.Add(part);
            }
        }

        return Root + string.Join('/', parts);
    }

    public static string Name(string path) => path[(path.TrimEnd('/').LastIndexOf('/') + 1)..].TrimEnd('/');

    /// <summary>Null for the root.</summary>
    public static string? Parent(string path)
    {
        var normalized = Normalize(path);
        return normalized == Root ? null : normalized[..Math.Max(1, normalized.LastIndexOf('/'))];
    }

    /// <summary>The path and everything above it, beginning with the root.</summary>
    public static IReadOnlyList<(string Name, string Path)> Crumbs(string path)
    {
        var crumbs = new List<(string, string)> { (Root, Root) };
        var current = string.Empty;
        foreach (var part in Normalize(path).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current += "/" + part;
            crumbs.Add((part, current));
        }

        return crumbs;
    }
}
