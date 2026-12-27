using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Abstractions;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;

namespace LogDetective.Desktop.ViewModels;

/// <summary>Home screen (screen 1): recent workspaces and files, quick actions.</summary>
public sealed partial class HomeViewModel(WorkspaceSession session) : ObservableObject, INavigationAware
{
    public WorkspaceSession Session => session;

    public ObservableCollection<WorkspaceSummary> Workspaces { get; } = [];

    public MainViewModel? Shell { get; set; }

    public void OnNavigatedTo() => _ = RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var list = await session.ListAsync();
        Workspaces.Clear();
        foreach (var workspace in list)
        {
            Workspaces.Add(workspace);
        }

        await session.RefreshActivityAsync();
    }

    [RelayCommand]
    private async Task OpenWorkspaceAsync(WorkspaceSummary? summary)
    {
        if (summary is not null && Shell is not null)
        {
            await Shell.SwitchWorkspaceAsync(summary.Id);
        }
    }

    [RelayCommand]
    private async Task OpenRecentAsync(RecentItem? item)
    {
        if (item is not null && Shell is not null)
        {
            await Shell.OpenPathsAsync([item.Value]);
        }
    }
}
