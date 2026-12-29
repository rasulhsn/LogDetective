using System.Collections.ObjectModel;
using System.IO.Enumeration;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Common;
using LogDetective.Application.Remote;
using LogDetective.Application.Sources;
using LogDetective.Desktop.Services;

namespace LogDetective.Desktop.ViewModels.Remote;

/// <summary>One line of a remote directory.</summary>
public sealed partial class RemoteEntryRow(RemoteEntry entry, bool isChosen, Action<RemoteEntryRow> chosenChanged) : ObservableObject
{
    public RemoteEntry Entry => entry;

    public string Name => entry.Name;

    /// <summary>A source keeps its paths in one text with "|" between them, so a name with that sign cannot be part of it.</summary>
    public bool CanChoose => (entry.IsFile || entry.IsDirectory) && !entry.Path.Contains('|');

    public string Size => entry.IsFile ? ByteText.Format(entry.Size) : string.Empty;

    public DateTimeOffset ModifiedAt => entry.ModifiedAt;

    public string Kind => entry.Kind switch
    {
        RemoteEntryKind.Directory => entry.IsLink ? "Directory (link)" : "Directory",
        RemoteEntryKind.BrokenLink => "Broken link",
        RemoteEntryKind.Other => "Not a file",
        _ => FileKind() + (entry.IsLink ? " (link)" : string.Empty),
    };

    public string Icon => entry.IsDirectory ? Controls.Icons.Folder : entry.IsFile ? Controls.Icons.File : Controls.Icons.Link;

    /// <summary>Directories stay together in front, whichever way the list is sorted by name.</summary>
    public string NameKey => (entry.IsDirectory ? "0" : "1") + entry.Name;

    public long SizeKey => entry.IsFile ? entry.Size : -1;

    [ObservableProperty] private bool isChosen = isChosen;

    partial void OnIsChosenChanged(bool value) => chosenChanged(this);

    private string FileKind() => RemoteTransferEstimate.IsGzip(entry.Name) || RemoteTransferEstimate.IsZip(entry.Name) ? "Compressed log"
        : LogFileNames.IsLog(entry.Name) ? "Log file" : "File";
}

/// <summary>A file or directory that will be part of the source.</summary>
public sealed record ChosenPath(string Path, bool IsDirectory, long? Size)
{
    public string Icon => IsDirectory ? Controls.Icons.Folder : Controls.Icons.File;

    public string Details => IsDirectory ? "all log files in it" : Size is { } size ? ByteText.Format(size) : string.Empty;
}

/// <summary>
/// Browses the files of a server and collects what the source will read (step 4). Everything is asked for in the background;
/// a new request replaces the one that is still running.
/// </summary>
public sealed partial class RemoteExplorerViewModel(IRemoteProfileStore places, RemoteSessionPool sessions, IRemotePreviewer previewer) : ObservableObject, IAsyncDisposable
{
    private readonly Stack<string> _back = new();
    private readonly Stack<string> _forward = new();
    private readonly LatestRequest _navigation = new();
    private readonly LatestRequest _previews = new();
    private IReadOnlyList<RemoteEntry> _content = [];
    private BrowsingSession? _session;

    public ObservableCollection<RemoteTreeNode> Tree { get; } = [];

    public BatchObservableCollection<RemoteEntryRow> Entries { get; } = [];

    public ObservableCollection<ChosenPath> Chosen { get; } = [];

    public ObservableCollection<PageLinkItem> Crumbs { get; } = [];

    public ObservableCollection<string> Favourites { get; } = [];

    public ObservableCollection<string> Recent { get; } = [];

    /// <summary>What the address box shows; it can differ from <see cref="Directory"/> while the user types.</summary>
    [ObservableProperty] private string address = RemotePath.Root;
    [ObservableProperty] private string directory = RemotePath.Root;
    [ObservableProperty] private string? filter;
    [ObservableProperty] private bool onlyLogs;
    [ObservableProperty] private bool isLoading;
    [ObservableProperty] private string? status;
    [ObservableProperty] private string? error;
    [ObservableProperty] private bool isFavourite;
    [ObservableProperty] private RemoteEntryRow? selected;
    [ObservableProperty] private RemotePreview? preview;
    [ObservableProperty] private bool isPreviewLoading;

    public bool HasChosen => Chosen.Count > 0;

    /// <summary>Connects and shows the first directory.</summary>
    /// <param name="chosen">Paths an existing source already reads.</param>
    public async Task OpenAsync(RemoteConnectionProfile profile, IReadOnlyList<string> chosen)
    {
        // Going back a step and forward again finds everything as it was left.
        var isSameServer = _session?.ProfileId == profile.Id;
        await CloseAsync();
        _session = new BrowsingSession(sessions, profile.Id);
        if (!isSameServer)
        {
            Chosen.Clear();
            Tree.Clear();
            _back.Clear();
            _forward.Clear();
            foreach (var path in chosen)
            {
                Chosen.Add(new ChosenPath(path, !LogFileNames.IsLog(path), null));
            }
        }

        NotifyChosen();
        var start = profile.InitialDirectory ?? (chosen.Count > 0 ? RemotePath.Parent(chosen[0]) : null);
        await LoadAsync(isSameServer ? Directory : start, null);
    }

    [RelayCommand]
    private Task GoAsync(string? path) => string.IsNullOrWhiteSpace(path) ? Task.CompletedTask : LoadAsync(RemotePath.Combine(Directory, path.Trim()), _back);

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private Task BackAsync() => MoveAsync(_back, _forward);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private Task ForwardAsync() => MoveAsync(_forward, _back);

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private Task UpAsync() => GoAsync(RemotePath.Parent(Directory));

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync(Directory, null);

    [RelayCommand]
    private void CancelLoading()
    {
        _navigation.Cancel();
        IsLoading = false;
        Status = "Loading was cancelled.";
    }

    /// <summary>Opens a directory, or chooses a file.</summary>
    [RelayCommand]
    private async Task OpenEntryAsync(RemoteEntryRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (row.Entry.IsDirectory)
        {
            await GoAsync(row.Entry.Path);
        }
        else if (row.CanChoose)
        {
            row.IsChosen = !row.IsChosen;
        }
    }

    /// <summary>Chooses all given rows, or takes them back when all of them are chosen already.</summary>
    [RelayCommand]
    private void ToggleChosen(System.Collections.IList? rows)
    {
        var usable = rows?.OfType<RemoteEntryRow>().Where(r => r.CanChoose).ToList() ?? [];
        var choose = usable.Any(r => !r.IsChosen);
        usable.ForEach(r => r.IsChosen = choose);
    }

    [RelayCommand]
    private void ChooseDirectory()
    {
        if (Chosen.All(c => c.Path != Directory))
        {
            Chosen.Add(new ChosenPath(Directory, true, null));
            NotifyChosen();
        }
    }

    [RelayCommand]
    private void RemoveChosen(ChosenPath? path)
    {
        if (path is null || !Chosen.Remove(path))
        {
            return;
        }

        if (Entries.FirstOrDefault(e => e.Entry.Path == path.Path) is { } row)
        {
            row.IsChosen = false;
        }

        NotifyChosen();
    }

    [RelayCommand]
    private void ClearChosen()
    {
        Chosen.Clear();
        foreach (var row in Entries)
        {
            row.IsChosen = false;
        }

        NotifyChosen();
    }

    [RelayCommand]
    private async Task ToggleFavouriteAsync()
    {
        if (_session is { } session)
        {
            await places.SetFavouriteAsync(session.ProfileId, Directory, !IsFavourite, CancellationToken.None);
            await ShowPlacesAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _navigation.Cancel();
        _previews.Cancel();
        await CloseAsync();
    }

    private bool CanGoBack => _back.Count > 0;

    private bool CanGoForward => _forward.Count > 0;

    private bool CanGoUp => Directory != RemotePath.Root;

    private Task MoveAsync(Stack<string> from, Stack<string> to) => from.TryPop(out var path) ? LoadAsync(path, to, isHistory: true) : Task.CompletedTask;

    /// <param name="path">Null opens the directory the server starts in.</param>
    /// <param name="history">Where the current directory is remembered.</param>
    private async Task LoadAsync(string? path, Stack<string>? history, bool isHistory = false)
    {
        if (_session is not { } session)
        {
            return;
        }

        var cancellationToken = _navigation.Next();
        (IsLoading, Error, Status) = (true, null, "Loading…");
        try
        {
            var (shown, content) = await Task.Run(async () =>
            {
                var lease = await session.ConnectAsync(cancellationToken);
                var target = path ?? lease.Files.HomeDirectory;
                return (target, await ListAsync(lease, target, cancellationToken));
            }, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (shown != Directory && history is not null)
            {
                history.Push(Directory);
                if (!isHistory)
                {
                    _forward.Clear();
                }
            }

            (_content, Directory, Address, Selected, Preview) = (content, shown, shown, null, null);
            Crumbs.Clear();
            foreach (var (name, crumb) in RemotePath.Crumbs(shown))
            {
                Crumbs.Add(new PageLinkItem(name, crumb));
            }

            ShowEntries();
            await places.AddRecentAsync(session.ProfileId, shown, CancellationToken.None);
            await ShowPlacesAsync();
            Reveal(shown);
            IsLoading = false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Another request took over, or the user stopped this one and was told so.
        }
        catch (ObjectDisposedException)
        {
            // The window was closed.
        }
        catch (RemoteException ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                (IsLoading, Status, Error) = (false, null, path is null ? ex.Message : $"{path}: {ex.Message}");
            }
        }
        finally
        {
            BackCommand.NotifyCanExecuteChanged();
            ForwardCommand.NotifyCanExecuteChanged();
            UpCommand.NotifyCanExecuteChanged();
        }
    }

    private static Task<IReadOnlyList<RemoteEntry>> ListAsync(RemoteLease lease, string directory, CancellationToken cancellationToken) =>
        lease.RunAsync<IReadOnlyList<RemoteEntry>>(async files =>
        {
            var entries = new List<RemoteEntry>();
            await foreach (var entry in files.ListAsync(directory, cancellationToken))
            {
                entries.Add(entry);
            }

            return entries;
        }, cancellationToken);

    private async Task CloseAsync()
    {
        if (_session is { } session)
        {
            _session = null;
            await session.DisposeAsync();
        }
    }

    partial void OnFilterChanged(string? value) => ShowEntries();

    partial void OnOnlyLogsChanged(bool value) => ShowEntries();

    private void ShowEntries()
    {
        var chosen = Chosen.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        var shown = _content
            .Where(e => (!OnlyLogs || e.IsDirectory || LogFileNames.IsLog(e.Name)) && Matches(e.Name))
            .OrderBy(e => !e.IsDirectory).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e => new RemoteEntryRow(e, chosen.Contains(e.Path), OnRowChosen))
            .ToList();
        Entries.ReplaceWith(shown);
        Status = $"{CountedText(_content.Count(e => e.IsDirectory), "directory", "directories")}, {CountedText(_content.Count(e => !e.IsDirectory), "file", "files")}" +
                 (shown.Count < _content.Count ? $" · {_content.Count - shown.Count:N0} hidden by the filter" : string.Empty);
    }

    private static string CountedText(int count, string one, string many) => $"{count:N0} {(count == 1 ? one : many)}";

    /// <summary>With a * or ? the filter describes the whole name, otherwise a part of it.</summary>
    private bool Matches(string name)
    {
        var pattern = Filter?.Trim();
        return string.IsNullOrEmpty(pattern) ||
               (pattern.AsSpan().ContainsAny('*', '?') ? FileSystemName.MatchesSimpleExpression(pattern, name) : name.Contains(pattern, StringComparison.OrdinalIgnoreCase));
    }

    private void OnRowChosen(RemoteEntryRow row)
    {
        var known = Chosen.FirstOrDefault(c => c.Path == row.Entry.Path);
        if (row.IsChosen && known is null)
        {
            Chosen.Add(new ChosenPath(row.Entry.Path, row.Entry.IsDirectory, row.Entry.IsFile ? row.Entry.Size : null));
        }
        else if (!row.IsChosen && known is not null)
        {
            Chosen.Remove(known);
        }

        NotifyChosen();
    }

    private void NotifyChosen() => OnPropertyChanged(nameof(HasChosen));

    private async Task ShowPlacesAsync()
    {
        if (_session is not { } session)
        {
            return;
        }

        var locations = await places.GetLocationsAsync(session.ProfileId, CancellationToken.None);
        Favourites.Clear();
        Recent.Clear();
        foreach (var location in locations)
        {
            (location.IsFavourite ? Favourites : Recent).Add(location.Path);
        }

        IsFavourite = Favourites.Contains(Directory);
    }

    // ---- Tree --------------------------------------------------------------------------------------------------

    /// <summary>Opens the tree down to the shown directory. What was just listed is used, the levels above load by themselves.</summary>
    private void Reveal(string path)
    {
        if (Tree.Count == 0)
        {
            Tree.Add(new RemoteTreeNode(RemotePath.Root, RemotePath.Root, node => _ = LoadChildrenAsync(node)));
        }

        var node = Tree[0];
        foreach (var (name, crumb) in RemotePath.Crumbs(path).Skip(1))
        {
            node.IsExpanded = true;
            node = node.Child(name, crumb);
        }

        node.SetChildren(Directories(_content));
        node.IsExpanded = true;
        node.IsSelected = true;
    }

    private async Task LoadChildrenAsync(RemoteTreeNode node)
    {
        if (_session is not { } session)
        {
            return;
        }

        try
        {
            var content = await Task.Run(async () => await ListAsync(await session.ConnectAsync(CancellationToken.None), node.Path, CancellationToken.None));
            if (!node.IsLoaded)
            {
                node.SetChildren(Directories(content));
            }
        }
        catch (ObjectDisposedException)
        {
            // The window was closed.
        }
        catch (RemoteException ex)
        {
            // The way down to a known directory stays visible even when a directory above it cannot be listed.
            node.SetChildren(node.Children.Where(c => c.Path.Length > 0).Select(c => (c.Name, c.Path)).ToList());
            if (ex.Kind != RemoteErrorKind.PermissionDenied)
            {
                Error = $"{node.Path}: {ex.Message}";
            }
        }
    }

    private static IEnumerable<(string Name, string Path)> Directories(IEnumerable<RemoteEntry> content) => content.Where(e => e.IsDirectory).Select(e => (e.Name, e.Path));

    // ---- Preview -----------------------------------------------------------------------------------------------

    partial void OnSelectedChanged(RemoteEntryRow? value) => _ = ShowPreviewAsync(value);

    private async Task ShowPreviewAsync(RemoteEntryRow? row)
    {
        var cancellationToken = _previews.Next();
        Preview = null;
        IsPreviewLoading = false;
        if (row is not { Entry.IsFile: true } || _session is not { } session)
        {
            return;
        }

        try
        {
            // Moving through the list with the keyboard must not ask for every file on the way.
            await Task.Delay(200, cancellationToken);
            IsPreviewLoading = true;
            var result = await Task.Run(async () => await previewer.PreviewAsync(await session.ConnectAsync(cancellationToken), row.Entry, cancellationToken), cancellationToken);
            if (!cancellationToken.IsCancellationRequested)
            {
                (Preview, IsPreviewLoading) = (result, false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or RemoteException)
        {
            // Nothing to say when another file was selected or the window was closed. Otherwise the connection ended.
            if (!cancellationToken.IsCancellationRequested)
            {
                (Preview, IsPreviewLoading) = (new RemotePreview(null, null, null, ex is RemoteException ? ex.Message : "The connection ended before the preview was read. Select the file again."), false);
            }
        }
    }
}

/// <summary>One part of the path above the list.</summary>
public sealed record PageLinkItem(string Name, string Path);
