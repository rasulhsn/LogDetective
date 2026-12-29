using System.IO;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Settings;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels.Definitions;
using LogDetective.Desktop.ViewModels.Investigation;
using LogDetective.Desktop.ViewModels.Quality;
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
        Home = home;
        home.Shell = this;
        Navigation = CreateNavigation();
        QuickAccess = new CommandPaletteViewModel(QuickAccessItems);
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

    public HomeViewModel Home { get; }

    public string WorkspaceName => Session.Current?.Name ?? "No workspace";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunPage), nameof(CancelPage), nameof(ExportPage))]
    private object? currentPage;

    // Pages without a main action of their own leave the shortcuts to the explorer.
    private IRunnablePage Runnable => CurrentPage as IRunnablePage ?? Explorer;

    public ICommand RunPage => Runnable.RunPage;

    public ICommand CancelPage => Runnable.CancelPage;

    public ICommand ExportPage => Runnable.ExportPage ?? Explorer.ExportAllCommand;

    /// <summary>All pages in the order of an investigation.</summary>
    public IReadOnlyList<PageGroup> Navigation { get; }

    public CommandPaletteViewModel QuickAccess { get; }

    public bool ShowNavigationNames => _settings.Current.ShowNavigationNames;

    public bool ShowSidePanel => _settings.Current.ShowSidePanel;

    partial void OnCurrentPageChanged(object? value)
    {
        foreach (var link in Navigation.SelectMany(g => g.Pages))
        {
            link.IsCurrent = link.Page == value?.GetType();
        }
    }

    private IReadOnlyList<PageGroup> CreateNavigation() =>
    [
        new(null,
        [
            new("Home", Icons.Home, "Workspaces, recent files and first steps", null, typeof(HomeViewModel), GoHomeCommand),
        ]),
        new("SEARCH",
        [
            new("Log Explorer", Icons.Search, "Search, filter and follow records", "Ctrl+1", typeof(LogExplorerViewModel), GoExplorerCommand),
            new("Query", Icons.Code, "Ask questions in LDQL, as text or in the visual builder", "Ctrl+8", typeof(QueryViewModel), GoQueryCommand),
            new("Patterns", Icons.Steps, "Find processes that stop, repeat or run in the wrong order", "Ctrl+9", typeof(PatternsViewModel), GoPatternsCommand),
        ]),
        new("ANALYZE",
        [
            new("Investigate", Icons.Flow, "Transactions as waterfall, sequence, service map, timeline and time machine", "Ctrl+I", typeof(InvestigationViewModel), GoInvestigationCommand),
            new("Clock Analysis", Icons.Clock, "Whether the clocks of the services agree, and a timeline with corrections", "Ctrl+L", typeof(ClockAnalysisViewModel), GoClocksCommand),
            new("Findings", Icons.Bulb, "Automatic checks of the loaded records", "Ctrl+J", typeof(FindingsViewModel), GoFindingsCommand),
            new("Log Quality", Icons.Shield, "How useful, complete and safe the logs are, and how to improve them", "Ctrl+Q", typeof(LogQualityViewModel), GoQualityCommand),
            new("Error Analysis", Icons.Bug, "Errors grouped by their cause", "Ctrl+2", typeof(ErrorAnalysisViewModel), GoErrorsCommand),
            new("Correlation", Icons.Link, "Everything that shares one identifier, across all sources", "Ctrl+3", typeof(CorrelationViewModel), GoCorrelationCommand),
            new("Analytics", Icons.Chart, "Volume, levels, services and most frequent messages", "Ctrl+5", typeof(AnalyticsViewModel), GoAnalyticsCommand),
            new("Compare", Icons.Compare, "What differs between two sources", "Ctrl+6", typeof(ComparisonViewModel), GoComparisonCommand),
        ]),
        new("DOCUMENT",
        [
            new("Notes", Icons.Note, "Write down what you find", "Ctrl+7", typeof(NotesViewModel), GoNotesCommand),
            new("Report", Icons.Report, "Investigation report as HTML or PDF", "Ctrl+R", typeof(ReportViewModel), GoReportCommand),
        ]),
        new("SET UP",
        [
            new("Sources", Icons.Source, "Files, databases, log servers and containers", "Ctrl+4", typeof(SourceManagerViewModel), GoSourcesCommand),
            new("Definitions", Icons.Sliders, "Formats, virtual fields, correlation and detection rules", "Ctrl+0", typeof(DefinitionsViewModel), GoDefinitionsCommand),
            new("Settings", Icons.Settings, "Appearance, limits, masking and plugins", null, typeof(SettingsViewModel), GoSettingsCommand),
        ]),
    ];

    private IEnumerable<PaletteItem> QuickAccessItems()
    {
        var pages = Navigation.SelectMany(g => g.Pages).Select(p => new PaletteItem(p.Title, "Page", p.Icon, p.Shortcut, p.Open));
        PaletteItem[] commands =
        [
            new("Open files…", "Command", Icons.File, "Ctrl+O", OpenFilesCommand),
            new("Open folder…", "Command", Icons.Folder, "Ctrl+Shift+O", OpenFolderCommand),
            new("Search, run or analyze", "Command", Icons.Play, "F5", RunPage),
            new("Export…", "Command", Icons.Export, "Ctrl+E", ExportPage),
            new("Start live tail", "Command", Icons.Play, null, Explorer.StartTailCommand),
            new("Stop live tail", "Command", Icons.Stop, null, Explorer.StopTailCommand),
            new("Reset filters", "Command", Icons.Reset, null, Explorer.ResetFiltersCommand),
            new("Save current query…", "Command", Icons.Save, null, Explorer.SaveQueryCommand),
            new("Switch theme", "Command", Icons.Theme, "Ctrl+T", ToggleThemeCommand),
            new("Show or hide the side panel", "Command", Icons.Panel, "Ctrl+B", ToggleSidePanelCommand),
            new("New workspace…", "Workspace", Icons.Add, null, NewWorkspaceCommand),
            new("Rename workspace…", "Workspace", Icons.Edit, null, RenameWorkspaceCommand),
            new("Import workspace…", "Workspace", Icons.Import, null, ImportWorkspaceCommand),
            new("Export workspace…", "Workspace", Icons.Export, null, ExportWorkspaceCommand),
        ];
        var queries = Session.SavedQueries.Select(q => new PaletteItem(q.Name, "Saved query", Icons.Code, null, ApplySavedQueryCommand, q));
        return [.. pages, .. commands, .. queries];
    }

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
    [RelayCommand] private void GoQuery() => _navigation.NavigateTo<QueryViewModel>();
    [RelayCommand] private void GoPatterns() => _navigation.NavigateTo<PatternsViewModel>();
    [RelayCommand] private void GoInvestigation() => _navigation.NavigateTo<InvestigationViewModel>();
    [RelayCommand] private void GoClocks() => _navigation.NavigateTo<ClockAnalysisViewModel>();
    [RelayCommand] private void GoFindings() => _navigation.NavigateTo<FindingsViewModel>();
    [RelayCommand] private void GoQuality() => _navigation.NavigateTo<LogQualityViewModel>();
    [RelayCommand] private void GoReport() => _navigation.NavigateTo<ReportViewModel>();
    [RelayCommand] private void GoDefinitions() => _navigation.NavigateTo<DefinitionsViewModel>();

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

        await OpenDefinitionAsync(query.Definition);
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

        await OpenDefinitionAsync(item.Query);
    }

    private async Task OpenDefinitionAsync(QueryDefinition definition)
    {
        if (definition.Ldql is { } ldql)
        {
            await _navigation.NavigateTo<QueryViewModel>().OpenAsync(ldql, run: true);
            return;
        }

        _navigation.NavigateTo<LogExplorerViewModel>();
        await Explorer.ApplyDefinitionAsync(definition);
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
    private Task ToggleNavigationNamesAsync() => SaveLayoutAsync(_settings.Current with { ShowNavigationNames = !ShowNavigationNames });

    [RelayCommand]
    private Task ToggleSidePanelAsync() => SaveLayoutAsync(_settings.Current with { ShowSidePanel = !ShowSidePanel });

    private async Task SaveLayoutAsync(AppSettings settings)
    {
        await _settings.SaveAsync(settings, CancellationToken.None);
        OnPropertyChanged(nameof(ShowNavigationNames));
        OnPropertyChanged(nameof(ShowSidePanel));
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
