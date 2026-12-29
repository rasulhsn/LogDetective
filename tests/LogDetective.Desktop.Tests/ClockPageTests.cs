using LogDetective.Application.Clocks;
using LogDetective.Desktop.Controls.Charts;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.ViewModels.Investigation;
using LogDetective.Desktop.Views;
using LogDetective.Domain.Analysis;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;
using NSubstitute;

namespace LogDetective.Desktop.Tests;

[Collection("ui")]
public class ClockPageTests(UiHost ui)
{
    /// <summary>Moves every time of one service, as a wrong clock would.</summary>
    internal static LogEntry Shift(LogEntry entry, string service, TimeSpan by) => entry.ServiceName != service ? entry : entry with
    {
        Timestamp = entry.Timestamp + by,
        Attributes = entry.Attributes.ToDictionary(a => a.Key, a => a.Key.EndsWith("_unix_nano", StringComparison.Ordinal) && a.Value is long nano ? nano + (by.Ticks * 100) : a.Value),
    };

    private async Task<ClockAnalysisViewModel> OpenAsync(TimeSpan payments)
    {
        ui.Main.GoExplorerCommand.Execute(null);
        await ui.Main.Explorer.SearchCommand.ExecuteAsync(null);
        var results = ui.Get<ResultsStore>();
        results.Load(results.Entries.Select(e => Shift(e, "payments", payments)).ToList(), ResultAccuracy.ExactLocal, null);
        ui.Main.GoClocksCommand.Execute(null);
        var page = ui.Get<ClockAnalysisViewModel>();
        await page.EnsureAnalyzedAsync();
        return page;
    }

    [Fact]
    public Task An_offset_is_found_approved_shown_and_reset() => ui.RunAsync(async () =>
    {
        var page = await OpenAsync(TimeSpan.FromMilliseconds(2400));
        var session = ui.Get<WorkspaceSession>();
        try
        {
            Assert.Equal(1, page.ClocksWithIssues);
            var payments = page.Clocks.Single(c => c.Result.Origin == "payments");
            Assert.Equal(2400, payments.Result.Estimate!.Value.TotalMilliseconds, 150.0);
            Assert.InRange(TimeSpan.FromMilliseconds(2400), payments.Result.Lower!.Value, payments.Result.Upper!.Value);
            Assert.Same(payments, page.Selected);
            Assert.True(payments.HasSuggestion);
            Assert.NotEmpty(page.Examples);
            Assert.False(page.IsCorrecting);
            await Task.Delay(100);
            await ui.DrawAsync("clocks");
            Assert.NotEmpty(page.Comparison.Lanes);
            Assert.Contains("payments", System.Windows.Automation.AutomationProperties.GetName(ui.Find<ClockOffsetView>()));

            // Approving moves the views but not the records.
            var before = ui.Get<ResultsStore>().Entries.First(e => e.ServiceName == "payments").Timestamp;
            await page.ApproveSuggestionCommand.ExecuteAsync(null);
            Assert.True(page.IsCorrecting);
            Assert.Equal(before, ui.Get<ResultsStore>().Entries.First(e => e.ServiceName == "payments").Timestamp);
            await ui.DrawAsync("clocks-corrected");
            await page.AnalyzeCommand.ExecuteAsync(null);
            Assert.Equal(2400, page.Clocks.Single(c => c.Result.Origin == "payments").Result.Estimate!.Value.TotalMilliseconds, 150.0);

            ui.Main.GoInvestigationCommand.Execute(null);
            var investigation = ui.Get<InvestigationViewModel>();
            await investigation.EnsureAnalyzedAsync();
            Assert.Contains(investigation.Notes, n => n.Contains("Clock corrections are in use"));
            Assert.All(investigation.Transactions, t => Assert.True(t.Duration < TimeSpan.FromSeconds(2)));

            // Original times are one click away, and the correction is kept.
            page.UseCorrections = false;
            Assert.False(page.IsCorrecting);
            Assert.True(page.HasCorrections);
            await investigation.EnsureAnalyzedAsync();
            Assert.Contains(investigation.Transactions, t => t.Duration > TimeSpan.FromSeconds(2));
            page.UseCorrections = true;

            ui.Main.GoClocksCommand.Execute(null);
            page.Selected = page.Clocks.Single(c => c.Result.Origin == "payments");
            page.Selected.Manual = "2.4 parsecs";
            await page.ApplyManualCommand.ExecuteAsync(null);
            Assert.NotNull(page.Selected.Error);
            page.Selected.Manual = "-2.5s";
            await page.ApplyManualCommand.ExecuteAsync(null);
            Assert.Equal(TimeSpan.FromSeconds(-2.5), Assert.Single(session.Workspace.Relationships.ClockCorrections).Correction);
            page.Selected = page.Clocks.Single(c => c.Result.Origin == "payments");
            await page.ResetCorrectionCommand.ExecuteAsync(null);
            Assert.False(page.HasCorrections);
        }
        finally
        {
            await session.UpdateAsync(w => w with { Relationships = new RelationshipSettings() });
        }
    });

    [Fact]
    public Task A_finding_leads_to_its_original_records() => ui.RunAsync(async () =>
    {
        var page = await OpenAsync(TimeSpan.FromHours(4));
        ui.Find<ClockAnalysisView>().Tabs.SelectedIndex = 1;
        page.SelectedFinding = page.Findings.First(f => f.Finding.Kind == ClockIssueKind.TimeZone);
        page.SelectedEntry = page.SelectedFinding.Finding.Records[0];
        await ui.DrawAsync("clocks-findings");
        page.OpenEvidenceCommand.Execute(null);
        Assert.IsType<LogExplorerViewModel>(ui.Main.CurrentPage);
        Assert.Contains(ui.Get<ResultsStore>().Entries, e => e.ServiceName == "payments");

        ui.Main.GoClocksCommand.Execute(null);
        await page.EnsureAnalyzedAsync();
        ui.Find<ClockAnalysisView>().Tabs.SelectedIndex = 2;
        page.AddEventRuleCommand.Execute(null);
        page.EventRules[^1].Condition = "message STARTS";
        await page.SaveEventRulesCommand.ExecuteAsync(null);
        Assert.Contains("Not saved", page.SettingsMessage);
        await ui.DrawAsync("clocks-settings");
        page.RestoreEventRulesCommand.Execute(null);
        await page.SaveEventRulesCommand.ExecuteAsync(null);
        Assert.Equal("Saved.", page.SettingsMessage);
        ui.Find<ClockAnalysisView>().Tabs.SelectedIndex = 0;
    });

    [Fact]
    public Task Suggestions_are_used_only_after_a_question() => ui.RunAsync(async () =>
    {
        var page = await OpenAsync(TimeSpan.FromMilliseconds(-900));
        ui.Dialogs.Confirm("Use suggested corrections", Arg.Any<string>()).Returns(false);
        await page.ApproveAllCommand.ExecuteAsync(null);
        Assert.False(page.HasCorrections);
    });
}
