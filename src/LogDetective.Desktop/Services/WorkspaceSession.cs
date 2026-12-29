using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Definitions;
using LogDetective.Application.Fields;
using LogDetective.Application.Sources;
using LogDetective.Application.Workspaces;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Desktop.Services;

/// <summary>A source as shown in the sidebar, with its "include in query" selection.</summary>
public sealed partial class SourceItem : ObservableObject
{
    public SourceItem(LogSource source, bool isSelected)
    {
        Source = source;
        this.isSelected = isSelected;
    }

    [ObservableProperty]
    private LogSource source;

    [ObservableProperty]
    private bool isSelected;

    [ObservableProperty]
    private string? status;

    public string Id => Source.Id;

    public string Kind => Source.Type == LogSourceType.Sftp ? "SSH/SFTP" : Source.Type.ToString();

    public string Details => Source.ProviderId == FileSourceSettings.ProviderId
        ? string.Join(Environment.NewLine, FileSourceSettings.SplitPaths(Source.Configuration.Get(FileSourceSettings.Paths)))
        : Source.ProviderId;

    partial void OnSourceChanged(LogSource value)
    {
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(Details));
    }
}

/// <summary>
/// The open workspace and its observable collections. All persistence goes through <see cref="WorkspaceService"/>;
/// this class only keeps the UI state in step with it.
/// </summary>
public sealed partial class WorkspaceSession(WorkspaceService workspaces, IActivityStore activity, WorkspaceDefinitions definitions) : ObservableObject
{
    [ObservableProperty]
    private Workspace? current;

    public ObservableCollection<SourceItem> Sources { get; } = [];

    public ObservableCollection<SavedQuery> SavedQueries { get; } = [];

    public ObservableCollection<Bookmark> Bookmarks { get; } = [];

    public ObservableCollection<QueryHistoryItem> History { get; } = [];

    public ObservableCollection<RecentItem> RecentFiles { get; } = [];

    public ObservableCollection<InvestigationNote> Notes { get; } = [];

    public event EventHandler? WorkspaceSwitched;

    /// <summary>The time of a record with the corrections of this workspace, or the original time while they are off.</summary>
    public RecordClock Clock => Current is { } workspace
        ? RecordClock.Create(workspace.Relationships, workspace.Sources.ToDictionary(s => s.Id, s => s.Name))
        : RecordClock.Original;

    public Workspace Workspace => Current ?? throw new InvalidOperationException("No workspace is open.");

    /// <summary>Sources were ticked, added, changed or removed.</summary>
    public event EventHandler? SourcesChanged;

    public IReadOnlyList<LogSource> SelectedSources =>
        Sources.Where(s => s.IsSelected && s.Source.IsEnabled).Select(s => s.Source).ToList();

    public async Task OpenAsync(string? workspaceId, CancellationToken ct = default)
    {
        var workspace = await workspaces.OpenOrCreateDefaultAsync(workspaceId, ct);
        SetWorkspace(workspace, resetSelection: true);
        await RefreshActivityAsync(ct);
        WorkspaceSwitched?.Invoke(this, EventArgs.Empty);
    }

    public async Task<Workspace> CreateAsync(string name, CancellationToken ct = default)
    {
        var created = await workspaces.CreateAsync(name, null, ct);
        await OpenAsync(created.Id, ct);
        return Workspace;
    }

    public async Task RenameAsync(string name, CancellationToken ct = default) =>
        SetWorkspace(await workspaces.RenameAsync(Workspace, name, ct));

    public async Task DeleteCurrentAsync(CancellationToken ct = default)
    {
        await workspaces.DeleteAsync(Workspace, ct);
        await OpenAsync(null, ct);
    }

    public Task<IReadOnlyList<WorkspaceSummary>> ListAsync(CancellationToken ct = default) => workspaces.ListAsync(ct);

    public string Export() => workspaces.Export(Workspace);

    public async Task ImportAsync(string json, CancellationToken ct = default)
    {
        var imported = await workspaces.ImportAsync(json, ct);
        await OpenAsync(imported.Id, ct);
    }

    /// <summary>Adds files/folders as one source, selects only that source and returns it.</summary>
    public async Task<LogSource> AddFilesAsync(IReadOnlyList<string> paths, bool includeRotated, CancellationToken ct = default)
    {
        var (workspace, source) = await workspaces.AddFileSourceAsync(Workspace, paths, null, includeRotated, ct);
        SetWorkspace(workspace);
        foreach (var item in Sources)
        {
            item.IsSelected = item.Id == source.Id;
        }

        await RefreshActivityAsync(ct);
        return source;
    }

    /// <summary>Adds a configured source and selects it for searching.</summary>
    public async Task AddSourceAsync(LogSource source, CancellationToken ct = default)
    {
        SetWorkspace(await workspaces.UpdateSourceAsync(Workspace, source, ct));
        if (Sources.FirstOrDefault(s => s.Id == source.Id) is { } item)
        {
            item.IsSelected = true;
        }
    }

    public async Task UpdateSourceAsync(LogSource source, CancellationToken ct = default) =>
        SetWorkspace(await workspaces.UpdateSourceAsync(Workspace, source, ct));

    public async Task RemoveSourceAsync(LogSource source, CancellationToken ct = default) =>
        SetWorkspace(await workspaces.RemoveSourceAsync(Workspace, source, ct));

    public async Task<LogSource> DuplicateSourceAsync(LogSource source, CancellationToken ct = default)
    {
        var (workspace, copy) = await workspaces.DuplicateSourceAsync(Workspace, source, ct);
        SetWorkspace(workspace);
        return copy;
    }

    public async Task SaveQueryAsync(SavedQuery query, CancellationToken ct = default) =>
        SetWorkspace(await workspaces.SaveAsync(Workspace.WithSavedQuery(query, DateTimeOffset.UtcNow), ct));

    public async Task DeleteQueryAsync(SavedQuery query, CancellationToken ct = default) =>
        SetWorkspace(await workspaces.SaveAsync(Workspace.WithoutSavedQuery(query.Id, DateTimeOffset.UtcNow), ct));

    public async Task AddBookmarkAsync(Bookmark bookmark, CancellationToken ct = default) =>
        SetWorkspace(await workspaces.SaveAsync(Workspace.WithBookmark(bookmark, DateTimeOffset.UtcNow), ct));

    public async Task RemoveBookmarkAsync(Bookmark bookmark, CancellationToken ct = default) =>
        SetWorkspace(await workspaces.SaveAsync(Workspace.WithoutBookmark(bookmark.Id, DateTimeOffset.UtcNow), ct));

    public async Task SaveNoteAsync(InvestigationNote note, CancellationToken ct = default) =>
        SetWorkspace(await workspaces.SaveAsync(Workspace.WithNote(note, DateTimeOffset.UtcNow), ct));

    public async Task RemoveNoteAsync(InvestigationNote note, CancellationToken ct = default) =>
        SetWorkspace(await workspaces.SaveAsync(Workspace.WithoutNote(note.Id, DateTimeOffset.UtcNow), ct));

    /// <summary>Applies a change to the workspace and stores it.</summary>
    public async Task UpdateAsync(Func<Workspace, Workspace> change, CancellationToken ct = default) =>
        SetWorkspace(await workspaces.SaveAsync(change(Workspace), ct));

    public async Task SetIgnoredAsync(string fingerprint, bool ignored, CancellationToken ct = default)
    {
        var list = Workspace.IgnoredErrorFingerprints.Where(f => f != fingerprint).ToList();
        if (ignored)
        {
            list.Add(fingerprint);
        }

        SetWorkspace(await workspaces.SaveAsync(Workspace with { IgnoredErrorFingerprints = list }, ct));
    }

    public async Task RecordQueryAsync(QueryDefinition definition, CancellationToken ct = default)
    {
        await activity.AddQueryHistoryAsync(Workspace.Id, definition, ct);
        var history = await activity.GetQueryHistoryAsync(Workspace.Id, 20, ct);
        Replace(History, history);
    }

    public async Task RefreshActivityAsync(CancellationToken ct = default)
    {
        Replace(RecentFiles, (await workspaces.GetRecentAsync(null, 30, ct))
            .Where(i => i.Kind is RecentItemKind.File or RecentItemKind.Folder).Take(12));
        if (Current is not null)
        {
            Replace(History, await activity.GetQueryHistoryAsync(Current.Id, 20, ct));
        }
    }

    private void SetWorkspace(Workspace workspace, bool resetSelection = false)
    {
        var previouslySelected = resetSelection
            ? null
            : Sources.Where(s => s.IsSelected).Select(s => s.Id).ToHashSet();

        definitions.Use(workspace);
        Current = workspace;

        // Update items in place so bindings (and selection) survive.
        var byId = Sources.ToDictionary(s => s.Id);
        Sources.Clear();
        foreach (var source in workspace.Sources)
        {
            SourceNameConverter.Set(source.Id, source.Name);
            if (byId.TryGetValue(source.Id, out var existing) && !resetSelection)
            {
                existing.Source = source;
                Sources.Add(existing);
            }
            else
            {
                Sources.Add(new SourceItem(source, previouslySelected is null || previouslySelected.Count == 0 || previouslySelected.Contains(source.Id)));
            }
        }

        foreach (var item in Sources)
        {
            // Items stay in the list when the workspace changes, so they are not connected twice.
            item.PropertyChanged -= OnSourceItemChanged;
            item.PropertyChanged += OnSourceItemChanged;
        }

        SourcesChanged?.Invoke(this, EventArgs.Empty);
        Replace(SavedQueries, workspace.SavedQueries.OrderBy(q => q.Category).ThenBy(q => q.Name));
        Replace(Bookmarks, workspace.Bookmarks.OrderByDescending(b => b.CreatedAt));
        Replace(Notes, workspace.Notes.OrderByDescending(n => n.UpdatedAt));
    }

    private void OnSourceItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SourceItem.IsSelected))
        {
            SourcesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}
