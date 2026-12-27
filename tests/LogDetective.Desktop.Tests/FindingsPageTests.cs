using LogDetective.Application.Detection;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.ViewModels.Investigation;
using LogDetective.Desktop.Views;

namespace LogDetective.Desktop.Tests;

[Collection("ui")]
public class FindingsPageTests(UiHost ui)
{
    private async Task<FindingsViewModel> OpenAsync()
    {
        ui.Main.GoExplorerCommand.Execute(null);
        await ui.Main.Explorer.SearchCommand.ExecuteAsync(null);
        ui.Main.GoFindingsCommand.Execute(null);
        var page = ui.Get<FindingsViewModel>();
        await (page.AnalyzeCommand.ExecutionTask ?? Task.CompletedTask);
        return page;
    }

    [Fact]
    public Task Failures_are_found_and_lead_to_their_transaction() => ui.RunAsync(async () =>
    {
        var page = await OpenAsync();
        Assert.Contains(page.Findings, f => f.Finding.DetectorId == "retry-storm" && f.Finding.Service == "payments");
        page.Selected = page.Findings.First(f => f.Finding.DetectorId == "retry-storm");
        page.SelectedEntry = page.Selected.Finding.Evidence[0];
        await ui.DrawAsync("findings");
        page.SelectedGroup = page.Groups.First(g => g.Outcome == FindingRow.Describe(FindingBasis.Observed));
        Assert.All(page.Findings, f => Assert.Equal(FindingBasis.Observed, f.Finding.Basis));

        ui.Find<FindingsView>().Tabs.SelectedIndex = 1;
        page.SelectedTemplate = page.Templates[0];
        await ui.DrawAsync("findings-patterns");
        Assert.Contains(page.Templates, t => t.Text == "Payment failed for <*> gateway timeout");

        var entry = page.SelectedEntry!;
        await page.InvestigateCommand.ExecuteAsync(null);
        Assert.Same(entry, ui.Get<InvestigationViewModel>().SelectedEntry);
        Assert.True(ui.Main.CurrentPage is InvestigationViewModel);
    });

    [Fact]
    public Task Settings_of_a_check_are_validated_and_stored() => ui.RunAsync(async () =>
    {
        var page = await OpenAsync();
        ui.Find<FindingsView>().Tabs.SelectedIndex = 2;
        var retry = page.Detectors.Single(d => d.Detector.Id == "retry-storm");
        var repeats = retry.Settings.Single(s => s.Setting.Key == "repeats");
        repeats.Value = "many";
        await page.SaveDetectorsCommand.ExecuteAsync(null);
        await ui.DrawAsync("findings-checks");
        Assert.Contains("must be a number", retry.Error);
        Assert.Empty(ui.Get<WorkspaceSession>().Workspace.Detectors);

        repeats.Value = "9";
        await page.SaveDetectorsCommand.ExecuteAsync(null);
        Assert.Equal("9", Assert.Single(ui.Get<WorkspaceSession>().Workspace.Detectors).Values["repeats"]);
        Assert.DoesNotContain(page.AllFindings, f => f.Finding.DetectorId == "retry-storm");
        retry.ResetCommand.Execute(null);
        await page.SaveDetectorsCommand.ExecuteAsync(null);
        Assert.Empty(ui.Get<WorkspaceSession>().Workspace.Detectors);
        ui.Find<FindingsView>().Tabs.SelectedIndex = 0;
    });
}
