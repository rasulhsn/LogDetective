using System.Windows.Controls;
using System.Windows.Media;
using LogDetective.Application.Visualization;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.ViewModels.Investigation;
using LogDetective.Desktop.Views;
using LogDetective.Domain.Logs;

namespace LogDetective.Desktop.Tests;

[Collection("ui")]
public class InvestigationPageTests(UiHost ui)
{
    private async Task<InvestigationViewModel> OpenAsync(int tab, bool analyze = true)
    {
        ui.Main.GoExplorerCommand.Execute(null);
        await ui.Main.Explorer.SearchCommand.ExecuteAsync(null);
        ui.Main.GoInvestigationCommand.Execute(null);
        var page = ui.Get<InvestigationViewModel>();
        if (page.AnalyzeCommand.ExecutionTask is { } running)
        {
            await running;
        }

        await ui.DrawAsync("investigate");
        ui.Find<InvestigationView>().Tabs.SelectedIndex = tab;
        return page;
    }

    [Fact]
    public Task Waterfall_shows_the_failed_order() => ui.RunAsync(async () =>
    {
        var page = await OpenAsync(0);
        Assert.Equal(SampleLogs.Orders, page.Transactions.Count);
        Assert.True(page.SelectedTransaction!.Errors > 0);
        Assert.Equal(4, page.Trace.Rows.Count);
        Assert.Equal([0, 1, 2, 2], page.Trace.Rows.Select(r => r.Span.Depth));
        page.Trace.SelectedRow = page.Trace.Rows[^1];
        await ui.DrawAsync("investigate-waterfall");
        Assert.Equal(LogSeverity.Error, page.SelectedEntry!.Severity);
        Assert.Equal("payments", page.Map.Map.Nodes[page.Map.SelectedNode].Name);
        page.OnlyProblems = true;
        Assert.All(page.Transactions, t => Assert.NotEqual(StatusKind.Neutral, t.Kind));
        page.OnlyProblems = false;
    });

    [Fact]
    public Task Shortcuts_reach_the_visible_page_wherever_the_focus_is() => ui.RunAsync(async () =>
    {
        var page = await OpenAsync(0);
        Assert.Same(page.AnalyzeCommand, ui.Main.RunPage);
        Assert.Same(page.AnalyzeCancelCommand, ui.Main.CancelPage);
        Assert.Same(ui.Main.Explorer.ExportAllCommand, ui.Main.ExportPage);
        ui.Main.GoQueryCommand.Execute(null);
        Assert.Same(ui.Get<QueryViewModel>().ExportCommand, ui.Main.ExportPage);
        ui.Main.GoNotesCommand.Execute(null);
        Assert.Same(ui.Main.Explorer.SearchCommand, ui.Main.RunPage);
    });

    [Fact]
    public Task Diagram_marks_retries() => ui.RunAsync(async () =>
    {
        var page = await OpenAsync(1);
        page.SelectedTransaction = page.Transactions.First(t => t.Transaction.Confirmed.Count(m => m.Entry.Body.StartsWith("Payment started")) == 3);
        page.SelectRecord(page.SelectedTransaction.Transaction.Confirmed.First(m => m.Entry.Body.StartsWith("Payment started")).Entry);
        await ui.DrawAsync("investigate-sequence");
        Assert.Contains(page.Trace.Diagram!.Messages, m => m.Attempt == 3);
    });

    [Fact]
    public Task Map_can_be_grouped_rotated_and_arranged() => ui.RunAsync(async () =>
    {
        var page = await OpenAsync(2);
        var map = page.Map;
        page.SelectedEntry = null;
        await ui.DrawAsync("investigate-map");
        Assert.Equal(4, map.Map.Nodes.Count);
        Assert.Equal(3, map.Map.Edges.Count(e => e.Kind == Domain.Relationships.RelationshipKind.Confirmed));
        map.Is3D = true;
        map.Layout = GraphLayout.Find("force");
        map.SelectService("payments");
        await ui.DrawAsync("investigate-map-3d");
        Assert.NotEqual(Camera.Flat, map.Camera);
        map.GroupName = "backend";
        map.GroupCommand.Execute(null);
        await map.Updated;
        map.SelectService("shipping");
        map.GroupName = "backend";
        map.GroupCommand.Execute(null);
        await map.Updated;
        Assert.Equal(3, map.Map.Nodes.Count);
        Assert.Equal("backend", ui.Get<WorkspaceSession>().Workspace.View.GraphGroups["shipping"]);
        map.SelectService("shipping");
        map.GroupName = "";
        map.GroupCommand.Execute(null);
        await map.Updated;
        Assert.Equal(4, map.Map.Nodes.Count);
        map.Is3D = false;
        map.Layout = GraphLayout.All[0];
        map.MoveNodeCommand.Execute(new Controls.Charts.NodeMove(0, new GraphPoint(0.1, 0.2, 0)));
        Assert.Equal(0.2, map.Positions[0].Y);
        map.ArrangeAgainCommand.Execute(null);
        Assert.Empty(ui.Get<WorkspaceSession>().Workspace.View.GraphPositions);
    });

    [Fact]
    public Task Timeline_selects_and_zooms() => ui.RunAsync(async () =>
    {
        var page = await OpenAsync(3);
        await ui.DrawAsync("investigate-timeline-3d");
        var view = ui.Find<Controls.Charts.TimelineView>();
        var hit = Enumerable.Range(0, 400).Select(i => view.CellAt(new(view.ActualWidth * (i % 20) / 20, view.ActualHeight * (i / 20) / 20))).FirstOrDefault(c => c is not null);
        Assert.NotNull(hit);
        page.Timeline.Selected = hit;
        Assert.Equal(page.Timeline.Timeline.Cells[hit.Lane][hit.Interval].Count, page.Timeline.CellEntries.Count);
        page.Timeline.Is3D = false;
        page.Timeline.SelectedEntry = page.Timeline.CellEntries[0];
        await ui.DrawAsync("investigate-timeline");
        Assert.Same(page.Timeline.SelectedEntry, page.SelectedEntry);
        page.Timeline.ZoomToCommand.Execute(new Controls.Charts.TimeSpanSelection(SampleLogs.Start.AddMinutes(5), SampleLogs.Start.AddMinutes(10)));
        await page.Timeline.Updated;
        Assert.True(page.Timeline.Timeline.Totals.Sum(t => t.Count) < page.Transactions.Sum(t => t.Records));
        page.Timeline.ResetViewCommand.Execute(null);
        page.Timeline.Is3D = true;
    });

    [Fact]
    public Task Time_machine_moves_all_views() => ui.RunAsync(async () =>
    {
        var page = await OpenAsync(4);
        Assert.Null(page.CursorTime);
        page.Replay.NextErrorCommand.Execute(null);
        Assert.Equal(page.Replay.Position, page.CursorTime);
        Assert.Equal(LogSeverity.Error, page.Replay.Recent[0].Severity);
        page.Replay.SelectedEntry = page.Replay.Recent[0];
        await ui.DrawAsync("investigate-replay");
        Assert.True(page.SelectedTransaction!.Errors > 0);
        Assert.Contains(page.Map.Styles, s => s.IsActive);

        page.Replay.Speed = page.Replay.Speeds[^1];
        page.Replay.TogglePlayCommand.Execute(null);
        for (var i = 0; i < 100 && page.Replay.IsPlaying; i++)
        {
            await Task.Delay(50);
        }

        Assert.False(page.Replay.IsPlaying);
        page.Replay.SwitchOffCommand.Execute(null);
        Assert.Null(page.CursorTime);
        ui.Main.ToggleThemeCommand.Execute(null);
    });
}
