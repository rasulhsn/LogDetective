using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LogDetective.Application.Settings;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.Views;

namespace LogDetective.Desktop.Tests;

/// <summary>Navigation, quick access, side panel, themes and scrolling: what surrounds the pages.</summary>
[Collection("ui")]
public class ShellTests(UiHost ui)
{
    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task Every_page_opens_from_the_navigation(AppTheme theme) => ui.RunAsync(async () =>
    {
        await LoadAsync();
        await UseThemeAsync(theme);
        foreach (var link in ui.Main.Navigation.SelectMany(g => g.Pages))
        {
            link.Open.Execute(null);
            await IdleAsync();
            Assert.Equal(link.Page, ui.Main.CurrentPage?.GetType());
            Assert.Equal([link], ui.Main.Navigation.SelectMany(g => g.Pages).Where(p => p.IsCurrent));
            await ui.DrawAsync($"page-{link.Title.ToLowerInvariant().Replace(' ', '-')}-{theme.ToString().ToLowerInvariant()}");
        }

        await UseThemeAsync(AppTheme.Dark);
    });

    [Fact]
    public Task Records_of_several_files_are_one_timeline() => ui.RunAsync(async () =>
    {
        await LoadAsync();
        var times = ui.Main.Explorer.Entries.Select(e => e.Timestamp!.Value).ToList();
        Assert.True(ui.Main.Explorer.Entries.Select(e => e.ServiceName).Distinct().Count() > 1);
        Assert.Equal(times.Order(), times);
    });

    [Fact]
    public Task A_page_is_found_as_it_was_left() => ui.RunAsync(async () =>
    {
        await LoadAsync();
        var view = ui.Find<LogExplorerView>();
        var viewer = ui.FindIn<ScrollViewer>(ui.FindIn<DataGrid>(view));
        viewer.ScrollToVerticalOffset(900);
        await IdleAsync();
        Assert.Equal(900, viewer.VerticalOffset);

        ui.Main.GoSettingsCommand.Execute(null);
        await IdleAsync();
        ui.Main.GoExplorerCommand.Execute(null);
        await IdleAsync();

        Assert.Same(view, ui.Find<LogExplorerView>());
        Assert.Equal(900, viewer.VerticalOffset);
        viewer.ScrollToVerticalOffset(0);
    });

    [Fact]
    public Task Quick_access_finds_and_opens() => ui.RunAsync(async () =>
    {
        await LoadAsync();
        var quick = ui.Main.QuickAccess;
        quick.OpenCommand.Execute(null);
        quick.Text = "e";
        await IdleAsync();
        await ui.DrawAsync("quick-access");
        Assert.True(quick.Results.Count > 5);

        quick.Text = "err ana";
        Assert.Equal("Error Analysis", Assert.Single(quick.Results).Title);
        quick.RunCommand.Execute(null);
        Assert.False(quick.IsOpen);
        Assert.IsType<ErrorAnalysisViewModel>(ui.Main.CurrentPage);

        quick.OpenCommand.Execute(null);
        Assert.Equal(string.Empty, quick.Text);
        var first = quick.Selected;
        quick.PreviousCommand.Execute(null);
        Assert.Same(quick.Results[^1], quick.Selected);
        quick.NextCommand.Execute(null);
        Assert.Same(first, quick.Selected);
        quick.CloseCommand.Execute(null);
        Assert.False(quick.IsOpen);
    });

    [Fact]
    public Task Navigation_names_and_side_panel_are_remembered() => ui.RunAsync(async () =>
    {
        var settings = ui.Get<SettingsState>();
        await ui.Main.ToggleSidePanelCommand.ExecuteAsync(null);
        await ui.Main.ToggleNavigationNamesCommand.ExecuteAsync(null);
        await LoadAsync();
        await ui.DrawAsync("explorer-wide");
        Assert.False(settings.Current.ShowSidePanel);
        Assert.False(settings.Current.ShowNavigationNames);

        // Settings are read again from the file, as after a restart.
        await settings.LoadAsync(CancellationToken.None);
        Assert.False(ui.Main.ShowSidePanel);
        await ui.Main.ToggleSidePanelCommand.ExecuteAsync(null);
        await ui.Main.ToggleNavigationNamesCommand.ExecuteAsync(null);
        Assert.True(ui.Main.ShowSidePanel && ui.Main.ShowNavigationNames);
    });

    [Fact]
    public Task The_mouse_wheel_moves_the_innermost_area_that_can_move() => ui.RunAsync(async () =>
    {
        await LoadAsync();
        var grid = ui.FindIn<DataGrid>(ui.Find<LogExplorerView>());
        var viewer = ui.FindIn<ScrollViewer>(grid);
        viewer.ScrollToVerticalOffset(0);
        await IdleAsync();
        var row = ui.FindIn<DataGridCell>(grid);

        Assert.True(Wheel(row, -120));
        await IdleAsync();
        Assert.Equal(SystemParameters.WheelScrollLines * 24, viewer.VerticalOffset);
        Assert.True(Wheel(row, 120));
        await IdleAsync();
        Assert.Equal(0, viewer.VerticalOffset);

        // At the start there is nothing left to move, so the event goes on.
        Assert.False(Wheel(row, 120));
    });

    [Fact]
    public Task Transitions_end_in_the_normal_state() => ui.RunAsync(async () =>
    {
        await LoadAsync();
        Motion.Enabled = true;
        try
        {
            ui.Main.GoNotesCommand.Execute(null);
            ui.Main.GoExplorerCommand.Execute(null);
            await Task.Delay(500);
            var host = ui.Find<PageHost>();
            Assert.Equal(1, host.Child.Opacity);
            Assert.Equal(new Point(0, 0), host.Child.TranslatePoint(new Point(0, 0), host));

            var viewer = ui.FindIn<ScrollViewer>(ui.FindIn<DataGrid>(host));
            viewer.ScrollToVerticalOffset(0);
            await IdleAsync();
            var row = ui.FindIn<DataGridCell>(viewer);
            Wheel(row, -120);
            Wheel(row, -120);
            await Task.Delay(500);
            Assert.Equal(SystemParameters.WheelScrollLines * 48, viewer.VerticalOffset, 1.0);
            viewer.ScrollToVerticalOffset(0);
        }
        finally
        {
            Motion.Enabled = false;
        }
    });

    private async Task LoadAsync()
    {
        ui.Main.GoExplorerCommand.Execute(null);
        ui.Main.Explorer.ResetFiltersCommand.Execute(null);
        await ui.Main.Explorer.SearchCommand.ExecuteAsync(null);
        await IdleAsync();
    }

    private async Task UseThemeAsync(AppTheme theme)
    {
        var settings = ui.Get<SettingsState>();
        await settings.SaveAsync(settings.Current with { Theme = theme }, CancellationToken.None);
    }

    private static bool Wheel(UIElement target, int delta)
    {
        var e = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        target.RaiseEvent(e);
        return e.Handled;
    }

    private static async Task IdleAsync() => await System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
}
