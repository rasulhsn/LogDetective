using LogDetective.Application.Abstractions;
using LogDetective.Application.Sources;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Workspaces;

/// <summary>Workspace and source management use cases (FR-001..006).</summary>
public sealed class WorkspaceService(
    IWorkspaceRepository repository,
    IActivityStore activity,
    ISecretStore secrets,
    TimeProvider time)
{
    public const string DefaultWorkspaceName = "My Investigations";

    public Task<IReadOnlyList<WorkspaceSummary>> ListAsync(CancellationToken ct) => repository.ListAsync(ct);

    public async Task<Workspace> CreateAsync(string name, string? description, CancellationToken ct)
    {
        var workspace = Workspace.Create(name, time.GetUtcNow(), description);
        await repository.SaveAsync(workspace, ct);
        return workspace;
    }

    public async Task<Workspace> OpenAsync(string id, CancellationToken ct)
    {
        var workspace = await repository.GetAsync(id, ct)
                        ?? throw new KeyNotFoundException($"Workspace '{id}' was not found.");
        var now = time.GetUtcNow();
        workspace = workspace with { LastOpenedAt = now };
        await repository.SaveAsync(workspace, ct);
        await activity.AddRecentItemAsync(new RecentItem(RecentItemKind.Workspace, workspace.Id, workspace.Name, now), ct);
        return workspace;
    }

    /// <summary>Opens the given workspace, falling back to the most recent one or a new default workspace.</summary>
    public async Task<Workspace> OpenOrCreateDefaultAsync(string? preferredId, CancellationToken ct)
    {
        if (preferredId is not null && await repository.GetAsync(preferredId, ct) is not null)
        {
            return await OpenAsync(preferredId, ct);
        }

        var all = await repository.ListAsync(ct);
        var recent = all.OrderByDescending(w => w.LastOpenedAt ?? w.UpdatedAt).FirstOrDefault();
        if (recent is not null)
        {
            return await OpenAsync(recent.Id, ct);
        }

        var created = await CreateAsync(DefaultWorkspaceName, "Default workspace", ct);
        return await OpenAsync(created.Id, ct);
    }

    public async Task<Workspace> SaveAsync(Workspace workspace, CancellationToken ct)
    {
        var updated = workspace with { UpdatedAt = time.GetUtcNow() };
        await repository.SaveAsync(updated, ct);
        return updated;
    }

    public async Task<Workspace> RenameAsync(Workspace workspace, string name, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return await SaveAsync(workspace with { Name = name.Trim() }, ct);
    }

    public async Task DeleteAsync(Workspace workspace, CancellationToken ct)
    {
        foreach (var source in workspace.Sources)
        {
            await DeleteCredentialAsync(source, ct);
        }

        await repository.DeleteAsync(workspace.Id, ct);
    }

    /// <summary>Adds a file source (single file, several files or folders) to the workspace (FR-008, FR-010).</summary>
    public async Task<(Workspace Workspace, LogSource Source)> AddFileSourceAsync(
        Workspace workspace,
        IReadOnlyList<string> paths,
        string? name,
        bool includeRotated,
        CancellationToken ct)
    {
        if (paths.Count == 0)
        {
            throw new ArgumentException("At least one path is required.", nameof(paths));
        }

        var now = time.GetUtcNow();
        var existing = workspace.Sources.FirstOrDefault(s =>
            s.ProviderId == FileSourceSettings.ProviderId &&
            FileSourceSettings.SplitPaths(s.Configuration.Get(FileSourceSettings.Paths))
                .SequenceEqual(paths, StringComparer.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return (workspace, existing);
        }

        var source = new LogSource
        {
            Id = LogSource.NewId(),
            Name = name ?? DefaultFileSourceName(paths),
            ProviderId = FileSourceSettings.ProviderId,
            Type = LogSourceType.File,
            CreatedAt = now,
            IsEnabled = true,
            Configuration = LogSourceConfiguration.From(
                (FileSourceSettings.Paths, FileSourceSettings.JoinPaths(paths)),
                (FileSourceSettings.Parser, "auto"),
                (FileSourceSettings.Encoding, "auto"),
                (FileSourceSettings.IncludeRotated, includeRotated.ToString().ToLowerInvariant())),
        };

        var updated = await SaveAsync(workspace.WithSource(source, now), ct);
        foreach (var path in paths)
        {
            var kind = Directory.Exists(path) ? RecentItemKind.Folder : RecentItemKind.File;
            await activity.AddRecentItemAsync(new RecentItem(kind, path, Path.GetFileName(path.TrimEnd('\\', '/')), now), ct);
        }

        return (updated, source);
    }

    public async Task<Workspace> UpdateSourceAsync(Workspace workspace, LogSource source, CancellationToken ct) =>
        await SaveAsync(workspace.WithSource(source, time.GetUtcNow()), ct);

    public async Task<Workspace> RemoveSourceAsync(Workspace workspace, LogSource source, CancellationToken ct)
    {
        await DeleteCredentialAsync(source, ct);
        return await SaveAsync(workspace.WithoutSource(source.Id, time.GetUtcNow()), ct);
    }

    /// <summary>Duplicates a source configuration without its credentials (FR-006).</summary>
    public async Task<(Workspace Workspace, LogSource Source)> DuplicateSourceAsync(
        Workspace workspace, LogSource source, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var copy = source.Duplicate($"{source.Name} (copy)", now);
        return (await SaveAsync(workspace.WithSource(copy, now), ct), copy);
    }

    public string Export(Workspace workspace) => WorkspaceSerializer.Export(workspace);

    /// <summary>Imports an exported workspace as a new workspace. Ids are regenerated to avoid collisions.</summary>
    public async Task<Workspace> ImportAsync(string json, CancellationToken ct)
    {
        var imported = WorkspaceSerializer.Import(json);
        var now = time.GetUtcNow();
        var workspace = imported with
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedAt = now,
            UpdatedAt = now,
            LastOpenedAt = null,
            Sources = imported.Sources
                .Select(s => s with
                {
                    Id = LogSource.NewId(),
                    Configuration = s.Configuration with { CredentialReference = null },
                })
                .ToList(),
        };

        await repository.SaveAsync(workspace, ct);
        return workspace;
    }

    public Task<IReadOnlyList<RecentItem>> GetRecentAsync(RecentItemKind? kind, int limit, CancellationToken ct) =>
        activity.GetRecentItemsAsync(kind, limit, ct);

    private async Task DeleteCredentialAsync(LogSource source, CancellationToken ct)
    {
        if (source.Configuration.CredentialReference is { } reference)
        {
            await secrets.DeleteAsync(reference, ct);
        }
    }

    private static string DefaultFileSourceName(IReadOnlyList<string> paths)
    {
        var first = Path.GetFileName(paths[0].TrimEnd('\\', '/'));
        return paths.Count == 1 ? first : $"{first} (+{paths.Count - 1})";
    }
}
