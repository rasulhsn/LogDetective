using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Settings;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.Logging;

namespace LogDetective.Desktop.ViewModels;

/// <summary>Application shell: navigation, workspace commands and the sidebar.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly NavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly SettingsState _settings;
    private readonly ILogger<MainViewModel> _logger;

    public MainViewModel(
        NavigationService navigation,
        WorkspaceSession session,
        LogExplorerViewModel explorer,
        HomeViewModel home,
        IDialogService dialogs,
        SettingsState settings,
        ILogger<MainViewModel> logger)
    {
        _navigation = navigation;
        _dialogs = dialogs;
        _settings = settings;
        _logger = logger;
        Session = session;
        Explorer = explorer;
        home.Shell = this;
        _navigation.Navigated += (_, page) => CurrentPage = page;
        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkspaceSession.Current))
            {
                OnPropertyChanged(nameof(WorkspaceName));
            }
        };
    }

    public WorkspaceSession Session { get; }

    public LogExplorerViewModel Explorer { get; }

    public string WorkspaceName => Session.Current?.Name ?? "No workspace";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHome), nameof(IsExplorer), nameof(IsErrors), nameof(IsCorrelation), nameof(IsSources), nameof(IsSettings), nameof(IsAnalytics), nameof(IsComparison), nameof(IsNotes))]
    private object? currentPage;

    public bool IsHome => CurrentPage is HomeViewModel;
    public bool IsExplorer => CurrentPage is LogExplorerViewModel;
    public bool IsErrors => CurrentPage is ErrorAnalysisViewModel;
    public bool IsCorrelation => CurrentPage is CorrelationViewModel;
    public bool IsSources => CurrentPage is SourceManagerViewModel;
    public bool IsSettings => CurrentPage is SettingsViewModel;
    public bool IsAnalytics => CurrentPage is AnalyticsViewModel;
    public bool IsComparison => CurrentPage is ComparisonViewModel;
    public bool IsNotes => CurrentPage is NotesViewModel;

    public async Task InitializeAsync(IReadOnlyList<string> startupPaths)
    {
        await Session.OpenAsync(_settings.Current.LastWorkspaceId);
        await RememberWorkspaceAsync();

        if (startupPaths.Count > 0)
        {
            await OpenPathsAsync(startupPaths);
        }
        else if (Session.Sources.Count > 0)
        {
            _navigation.NavigateTo<LogExplorerViewModel>();
        }
        else
        {
            _navigation.NavigateTo<HomeViewModel>();
        }
    }

    // ---- Navigation --------------------------------------------------------------------------------------------

    [RelayCommand] private void GoHome() => _navigation.NavigateTo<HomeViewModel>();
    [RelayCommand] private void GoExplorer() => _navigation.NavigateTo<LogExplorerViewModel>();
    [RelayCommand] private void GoErrors() => _navigation.NavigateTo<ErrorAnalysisViewModel>();
    [RelayCommand] private void GoCorrelation() => _navigation.NavigateTo<CorrelationViewModel>();
    [RelayCommand] private void GoSources() => _navigation.NavigateTo<SourceManagerViewModel>();
    [RelayCommand] private void GoSettings() => _navigation.NavigateTo<SettingsViewModel>();
    [RelayCommand] private void GoAnalytics() => _navigation.NavigateTo<AnalyticsViewModel>();
    [RelayCommand] private void GoComparison() => _navigation.NavigateTo<ComparisonViewModel>();
    [RelayCommand] private void GoNotes() => _navigation.NavigateTo<NotesViewModel>();

    // ---- Opening files -----------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task OpenFilesAsync()
    {
        var files = _dialogs.OpenFiles("Open log files");
        if (files.Count > 0)
        {
            await OpenPathsAsync(files);
        }
    }

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        if (_dialogs.OpenFolder("Open a folder of log files") is { } folder)
        {
            await OpenPathsAsync([folder]);
        }
    }

    /// <summary>Opens files or folders (file picker, drag and drop, recent list, command line) and searches them.</summary>
    public async Task OpenPathsAsync(IReadOnlyList<string> paths)
    {
        var existing = paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        if (existing.Count == 0)
        {
            _dialogs.ShowError("Open", "The selected file or folder no longer exists.");
            return;
        }

        try
        {
            await Session.AddFilesAsync(existing, includeRotated: false);
            var explorer = _navigation.NavigateTo<LogExplorerViewModel>();
            await explorer.SearchCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Opening files failed");
            _dialogs.ShowError("Open", ex.Message);
        }
    }

    [RelayCommand]
    private Task OpenRecentAsync(RecentItem? item) => item is null ? Task.CompletedTask : OpenPathsAsync([item.Value]);

    // ---- Workspaces --------------------------------------------------------------------------------------------

    public async Task SwitchWorkspaceAsync(string id)
    {
        Explorer.StopTailCommand.Execute(null);
        await Session.OpenAsync(id);
        await RememberWorkspaceAsync();
        _navigation.NavigateTo<LogExplorerViewModel>();
    }

    [RelayCommand]
    private async Task NewWorkspaceAsync()
    {
        var name = _dialogs.Prompt("New workspace", "Name of the investigation:", $"Investigation {DateTime.Now:yyyy-MM-dd}");
        if (name is null)
        {
            return;
        }

        await Session.CreateAsync(name);
        await RememberWorkspaceAsync();
        _navigation.NavigateTo<HomeViewModel>();
    }

    [RelayCommand]
    private async Task RenameWorkspaceAsync()
    {
        if (Session.Current is null)
        {
            return;
        }

        var name = _dialogs.Prompt("Rename workspace", "New name:", Session.Current.Name);
        if (name is not null)
        {
            await Session.RenameAsync(name);
            OnPropertyChanged(nameof(WorkspaceName));
        }
    }

    [RelayCommand]
    private async Task DeleteWorkspaceAsync()
    {
        if (Session.Current is null ||
            !_dialogs.Confirm("Delete workspace", $"Delete the workspace '{Session.Current.Name}'? Its sources, saved queries and bookmarks are removed. Log files are not touched."))
        {
            return;
        }

        await Session.DeleteCurrentAsync();
        await RememberWorkspaceAsync();
        _navigation.NavigateTo<HomeViewModel>();
    }

    [RelayCommand]
    private async Task ExportWorkspaceAsync()
    {
        if (Session.Current is null)
        {
            return;
        }

        var path = _dialogs.SaveFile("Export workspace", "Log Detective workspace (*.ldworkspace.json)|*.ldworkspace.json",
            $"{string.Join("_", Session.Current.Name.Split(Path.GetInvalidFileNameChars()))}.ldworkspace.json");
        if (path is null)
        {
            return;
        }

        await File.WriteAllTextAsync(path, Session.Export());
        _dialogs.ShowInfo("Export workspace", "Workspace exported. Passwords, tokens and other secrets are never included.");
    }

    [RelayCommand]
    private async Task ImportWorkspaceAsync()
    {
        var path = _dialogs.OpenFile("Import workspace", "Log Detective workspace (*.json)|*.json|All files|*.*");
        if (path is null)
        {
            return;
        }

        try
        {
            await Session.ImportAsync(await File.ReadAllTextAsync(path));
            await RememberWorkspaceAsync();
            _navigation.NavigateTo<SourceManagerViewModel>();
        }
        catch (InvalidDataException ex)
        {
            _dialogs.ShowError("Import workspace", ex.Message);
        }
    }

    // ---- Sidebar items -----------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task ApplySavedQueryAsync(SavedQuery? query)
    {
        if (query is null)
        {
            return;
        }

        _navigation.NavigateTo<LogExplorerViewModel>();
        await Explorer.ApplyDefinitionAsync(query.Definition);
    }

    [RelayCommand]
    private async Task DeleteSavedQueryAsync(SavedQuery? query)
    {
        if (query is not null && _dialogs.Confirm("Delete saved query", $"Delete '{query.Name}'?"))
        {
            await Session.DeleteQueryAsync(query);
        }
    }

    [RelayCommand]
    private async Task RenameSavedQueryAsync(SavedQuery? query)
    {
        if (query is null || _dialogs.Prompt("Rename saved query", "New name:", query.Name) is not { } name)
        {
            return;
        }

        await Session.SaveQueryAsync(query with { Name = name });
    }

    [RelayCommand]
    private async Task ApplyHistoryAsync(QueryHistoryItem? item)
    {
        if (item is null)
        {
            return;
        }

        _navigation.NavigateTo<LogExplorerViewModel>();
        await Explorer.ApplyDefinitionAsync(item.Query);
    }

    [RelayCommand]
    private void OpenBookmark(Bookmark? bookmark)
    {
        if (bookmark is null)
        {
            return;
        }

        if (bookmark.Kind == BookmarkKind.ErrorGroup)
        {
            _navigation.NavigateTo<ErrorAnalysisViewModel>().SelectFingerprint(bookmark.Target);
        }
        else
        {
            _navigation.NavigateTo<LogExplorerViewModel>().SelectRecord(bookmark.SourceId ?? string.Empty, bookmark.Target);
        }
    }

    [RelayCommand]
    private async Task RemoveBookmarkAsync(Bookmark? bookmark)
    {
        if (bookmark is not null)
        {
            await Session.RemoveBookmarkAsync(bookmark);
        }
    }

    [RelayCommand]
    private async Task ToggleThemeAsync()
    {
        var next = _settings.Current.Theme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
        await _settings.SaveAsync(_settings.Current with { Theme = next }, CancellationToken.None);
    }

    [RelayCommand]
    private void About() => _dialogs.ShowInfo("About Log Detective",
        "Log Detective — one place to investigate logs from anywhere.\n\n" +
        "Local-first: your data stays on this computer. External sources are only ever read.\n" +
        $"Version {typeof(MainViewModel).Assembly.GetName().Version}");

    [RelayCommand]
    private static void Exit() => System.Windows.Application.Current.Shutdown();

    private async Task RememberWorkspaceAsync()
    {
        if (Session.Current is { } workspace && _settings.Current.LastWorkspaceId != workspace.Id)
        {
            await _settings.SaveAsync(_settings.Current with { LastWorkspaceId = workspace.Id }, CancellationToken.None);
        }

        OnPropertyChanged(nameof(WorkspaceName));
    }
}
