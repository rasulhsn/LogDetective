using LogDetective.Application.Sources;

namespace LogDetective.Application.Remote;

/// <param name="MaxDepth">0 reads the files of the directory itself, 1 also those of its direct subdirectories, and so on.</param>
public sealed record RemoteSearchLimits(int MaxDepth = 0, int MaxFiles = 200, int MaxDirectories = 2_000);

/// <param name="Problems">What could not be looked at. A result with problems is not the complete content of the selection.</param>
public sealed record RemoteFileSelection(IReadOnlyList<RemoteEntry> Files, IReadOnlyList<string> Problems)
{
    public long TotalBytes => Files.Sum(f => f.Size);
}

/// <summary>Turns selected files and directories into the files to read, within limits and without following link loops.</summary>
public static class RemoteFileFinder
{
    public static async Task<RemoteFileSelection> FindAsync(
        IRemoteFileSystem files, IReadOnlyList<string> paths, bool includeRotated, RemoteSearchLimits limits, CancellationToken cancellationToken)
    {
        var search = new Search(files, limits, cancellationToken);
        foreach (var path in paths)
        {
            await search.AddAsync(RemotePath.Normalize(path), includeRotated);
        }

        return new RemoteFileSelection(search.Found, search.Problems);
    }

    private sealed class Search(IRemoteFileSystem files, RemoteSearchLimits limits, CancellationToken cancellationToken)
    {
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
        private readonly HashSet<string> _visited = new(StringComparer.Ordinal);
        private bool _full;

        public List<RemoteEntry> Found { get; } = [];

        public List<string> Problems { get; } = [];

        public async Task AddAsync(string path, bool includeRotated)
        {
            try
            {
                if (await files.FindAsync(path, cancellationToken) is not { } entry)
                {
                    Problems.Add($"{path} does not exist.");
                }
                else if (entry.IsDirectory)
                {
                    await AddDirectoryAsync(path);
                }
                else if (!entry.IsFile)
                {
                    Problems.Add($"{path} is not a file or a directory.");
                }
                else if (includeRotated && RemotePath.Parent(path) is { } parent)
                {
                    await AddRotationSetAsync(entry, parent);
                }
                else
                {
                    Add(entry);
                }
            }
            catch (RemoteException ex) when (ex.Kind is RemoteErrorKind.PermissionDenied or RemoteErrorKind.NotFound)
            {
                Problems.Add($"{path}: {ex.Message}");
            }
        }

        private async Task AddRotationSetAsync(RemoteEntry active, string directory)
        {
            var siblings = new Dictionary<string, RemoteEntry>(StringComparer.Ordinal);
            try
            {
                await foreach (var sibling in files.ListAsync(directory, cancellationToken))
                {
                    if (sibling.IsFile)
                    {
                        siblings[sibling.Name] = sibling;
                    }
                }
            }
            catch (RemoteException ex) when (ex.Kind == RemoteErrorKind.PermissionDenied)
            {
                Problems.Add($"{directory} cannot be listed, so rotated files of {active.Name} are missing.");
            }

            siblings[active.Name] = active;
            foreach (var name in RotatedFiles.SetOf(active.Name, siblings.Keys, StringComparison.Ordinal))
            {
                Add(siblings[name]);
            }
        }

        private async Task AddDirectoryAsync(string start)
        {
            // Breadth first, so a limit cuts off the deepest files and not whole branches next to the start.
            var queue = new Queue<(string Path, int Depth)>([(start, 0)]);
            while (queue.TryDequeue(out var next) && !_full)
            {
                if (_visited.Count >= limits.MaxDirectories)
                {
                    Problems.Add($"More than {limits.MaxDirectories:N0} directories below {start}; the rest was not looked at.");
                    return;
                }

                var content = new List<RemoteEntry>();
                try
                {
                    // A link that leads back to a directory above it resolves to a path that was already visited.
                    if (!_visited.Add(await files.ResolveAsync(next.Path, cancellationToken)))
                    {
                        continue;
                    }

                    await foreach (var entry in files.ListAsync(next.Path, cancellationToken))
                    {
                        content.Add(entry);
                    }
                }
                catch (RemoteException ex) when (ex.Kind is RemoteErrorKind.PermissionDenied or RemoteErrorKind.NotFound)
                {
                    Problems.Add($"{next.Path}: {ex.Message}");
                    continue;
                }

                var logs = content.Where(e => e.IsFile && LogFileNames.IsLog(e.Name)).ToDictionary(e => e.Name, StringComparer.Ordinal);
                foreach (var name in RotatedFiles.Order(logs.Keys, StringComparison.Ordinal))
                {
                    Add(logs[name]);
                }

                if (next.Depth < limits.MaxDepth)
                {
                    foreach (var directory in content.Where(e => e.IsDirectory).OrderBy(e => e.Name, StringComparer.Ordinal))
                    {
                        queue.Enqueue((directory.Path, next.Depth + 1));
                    }
                }
            }
        }

        private void Add(RemoteEntry entry)
        {
            if (_full || !_seen.Add(entry.Path))
            {
                return;
            }

            if (Found.Count >= limits.MaxFiles)
            {
                _full = true;
                Problems.Add($"Only the first {limits.MaxFiles:N0} files are read. Raise the limit or choose fewer files.");
                return;
            }

            Found.Add(entry);
        }
    }
}
