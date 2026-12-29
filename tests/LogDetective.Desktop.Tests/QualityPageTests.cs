using System.IO;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using LogDetective.Application.Settings;
using LogDetective.Application.Quality;
using LogDetective.Desktop.Controls.Charts;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.ViewModels.Quality;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Sources;
using NSubstitute;

namespace LogDetective.Desktop.Tests;

[Collection("ui")]
public class QualityPageTests(UiHost ui)
{
    private LogQualityViewModel Page => ui.Get<LogQualityViewModel>();

    private WorkspaceSession Session => ui.Get<WorkspaceSession>();

    /// <summary>Opens the page with the two logs of this test as the only ticked sources, and puts everything back afterwards.</summary>
    private Task WithLogsAsync(Func<LogSource, LogSource, Task> test) => ui.RunAsync(async () =>
    {
        var ticked = Session.Sources.ToDictionary(s => s.Id, s => s.IsSelected);
        var folder = Path.Combine(ui.WorkingDirectory, "quality-" + Guid.NewGuid().ToString("N"));
        var before = await Session.AddFilesAsync([QualityLogs.WriteOld(folder)], includeRotated: false);
        var after = await Session.AddFilesAsync([QualityLogs.WriteNew(folder)], includeRotated: false);
        ui.Main.GoQualityCommand.Execute(null);
        try
        {
            Page.Scope.Select(QualityScopeKind.SelectedSources);
            Page.Scope.SelectedMode = Page.Scope.Modes.Single(m => m.Mode == QualityMode.Full);
            Tick(before);
            await test(before, after);
        }
        finally
        {
            ui.Dialogs.ClearReceivedCalls();
            Page.AnalyzeCancelCommand.Execute(null);
            Page.Report.IsOpen = false;
            Page.Scope.Reset();
            Page.Store.Clear();
            Page.State = QualityPageState.Ready;
            await Session.UpdateAsync(w => w with { Quality = new QualitySettings() });
            await Session.RemoveSourceAsync(before);
            await Session.RemoveSourceAsync(after);
            foreach (var source in Session.Sources)
            {
                source.IsSelected = ticked.GetValueOrDefault(source.Id, true);
            }
        }
    });

    private void Tick(params LogSource[] sources)
    {
        foreach (var item in Session.Sources)
        {
            item.IsSelected = sources.Any(s => s.Id == item.Id);
        }
    }

    private async Task AnalyzeAsync()
    {
        await Page.AnalyzeCommand.ExecuteAsync(null);
        Assert.True(Page.HasResult, Page.Status + " " + Page.StateReason);
    }

    private T Section<T>() where T : QualitySectionViewModel
    {
        var section = Page.Sections.OfType<T>().Single();
        Page.Current = section;
        return section;
    }

    private static void AssertNoSecret(string text) => Assert.All(QualityLogs.Secrets, s => Assert.DoesNotContain(s, text, StringComparison.OrdinalIgnoreCase));

    /// <summary>All texts that are on the screen now.</summary>
    private string ShownText() => string.Join("\n", ui.FindAll<TextBlock>().Select(t => t.Text).Concat(ui.FindAll<TextBox>().Select(t => t.Text)));

    [Fact]
    public Task From_the_score_to_the_original_records_in_three_steps() => WithLogsAsync(async (before, _) =>
    {
        Assert.Contains("(1)", Page.Scope.SelectedScope!.Name);
        await AnalyzeAsync();
        var overview = Section<OverviewViewModel>();
        await ui.DrawAsync("quality-overview");
        Assert.True(overview.HasScore, overview.Remark);
        Assert.True(overview.Critical > 0);
        Assert.Equal(QualityLogs.Records.ToString("N0"), overview.Records);
        Assert.NotEmpty(overview.Improvements);
        Assert.Contains(overview.ProblemServices, s => s.Name == "billing");

        overview.OpenCriticalCommand.Execute(null);
        var findings = Assert.IsType<QualityFindingsViewModel>(Page.Current);
        Assert.All(findings.Rows, r => Assert.Equal("Critical", r.Severity));
        var detail = findings.Detail!;
        Assert.NotNull(detail.Rule);
        Assert.NotEmpty(detail.Outcome.Evidence);
        await ui.DrawAsync("quality-findings");

        await detail.OpenRecordsCommand.ExecuteAsync(null);
        var explorer = ui.Get<LogExplorerViewModel>();
        Assert.Same(explorer, ui.Main.CurrentPage);
        Assert.Equal(detail.Outcome.Evidence.Count, explorer.Entries.Count);
        Assert.All(explorer.Entries, e => Assert.Equal(before.Id, e.SourceId));

        // One record is selected and can be read in full.
        ui.Main.GoQualityCommand.Execute(null);
        await detail.OpenRecordCommand.ExecuteAsync(detail.Outcome.Evidence[0]);
        Assert.NotNull(explorer.SelectedEntry);
        Assert.Equal(detail.Outcome.Evidence[0].RecordId, explorer.SelectedEntry!.RecordId);
        await ui.Main.Explorer.SearchCommand.ExecuteAsync(null);
    });

    [Fact]
    public Task Findings_are_filtered_and_every_empty_state_is_explained() => WithLogsAsync(async (_, _) =>
    {
        await AnalyzeAsync();
        var page = Section<QualityFindingsViewModel>();
        page.ClearFilterCommand.Execute(null);
        var all = page.Rows.Count;
        Assert.True(all > 5);
        Assert.All(page.Rows, r => Assert.True(r.Outcome.IsFinding));

        page.Category = page.Categories.Single(c => c.Value == QualityCategory.Security);
        Assert.InRange(page.Rows.Count, 1, all - 1);
        page.Service = "basket";
        Assert.All(page.Rows, r => Assert.True(r.Outcome.Services.Single(s => s.Name == "basket").Affected > 0));
        page.Text = "nothing has this name";
        await WaitAsync(() => page.HasNoMatch);
        await ui.DrawAsync("quality-findings-no-match");
        page.ClearFilterCommand.Execute(null);
        Assert.Equal(all, page.Rows.Count);

        page.Status = page.Statuses[0];
        Assert.True(page.Rows.Count >= all);
        foreach (var row in page.Rows.ToList())
        {
            page.Selected = row;
            Assert.NotNull(page.Detail);
            Assert.Equal(row.RuleId, page.Detail!.Rule!.Id);
        }

        await ui.DrawAsync("quality-findings-all");
        Assert.NotEmpty(page.Detail!.Settings);
        page.Detail.OpenSettingsCommand.Execute(null);
        var profiles = Assert.IsType<QualityProfilesViewModel>(Page.Current);
        Assert.Equal(page.Detail.Row.RuleId, profiles.Editor!.SelectedRule!.Rule.Id);
    });

    [Fact]
    public Task Secrets_are_shown_nowhere() => WithLogsAsync(async (before, after) =>
    {
        Tick(before, after);
        await AnalyzeAsync();
        var security = Section<SecurityViewModel>();
        await ui.DrawAsync("quality-security");
        Assert.Contains(security.Kinds, k => k.Rule.Outcome.IsFinding && k.Group.Contains("redential", StringComparison.Ordinal));
        Assert.Contains(security.Kinds, k => k.Rule.Outcome.IsFinding && k.Group.Contains("ersonal", StringComparison.Ordinal));
        foreach (var kind in security.Kinds.Where(k => k.Rule.Outcome.IsFinding))
        {
            security.Selected = kind;
            Assert.All(security.Detail!.Outcome.Evidence, e => AssertNoSecret(e.Text + e.Note));
            await ui.DrawAsync("quality-security-kind");
            AssertNoSecret(ShownText());
        }

        foreach (var section in Page.Sections)
        {
            Page.Current = section;
            await ui.DrawAsync("quality-" + section.Section.ToString().ToLowerInvariant());
            AssertNoSecret(ShownText());
        }

        // The notes and every kind of report are free of them too.
        var findings = Section<QualityFindingsViewModel>();
        findings.ClearFilterCommand.Execute(null);
        findings.Selected = findings.Rows.First(r => r.Outcome.Category == QualityCategory.Security);
        var notes = Session.Notes.Count;
        await findings.Detail!.AddToNotesCommand.ExecuteAsync(null);
        Assert.Equal(notes + 1, Session.Notes.Count);
        AssertNoSecret(Session.Notes[0].Text);

        var report = Page.Report;
        report.ToggleCommand.Execute(null);
        report.MaxEvidence = 30;
        report.IncludeExamples = true;
        await ui.DrawAsync("quality-report-options");
        var folder = Environment.GetEnvironmentVariable("LOGDETECTIVE_SHOTS") is { Length: > 0 } shots ? shots : ui.WorkingDirectory;
        foreach (var (extension, command) in new[] { (".pdf", report.SavePdfCommand), (".html", report.SaveHtmlCommand), (".json", report.SaveJsonCommand), (".csv", report.SaveCsvCommand) })
        {
            var path = Path.Combine(folder, "quality-report" + extension);
            ui.Dialogs.SaveFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Is<string>(n => n.EndsWith(extension))).Returns(path);
            await command.ExecuteAsync(null);
            Assert.True(report.StatusKind == StatusKind.Success, report.Status);
            var text = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path));
            Assert.True(text.Length > 500);
            AssertNoSecret(text);
        }
    });

    [Fact]
    public Task Categories_services_and_fields_lead_to_the_findings() => WithLogsAsync(async (_, _) =>
    {
        await AnalyzeAsync();
        var categories = Section<CategoriesViewModel>();
        foreach (var bar in categories.Bars)
        {
            categories.SelectCommand.Execute(bar.Key);
            Assert.NotEmpty(categories.Rules);
            Assert.False(string.IsNullOrEmpty(categories.Calculation));
        }

        var rule = categories.Rules.First();
        categories.OpenRuleCommand.Execute(rule);
        Assert.Equal(rule.RuleId, ((QualityFindingsViewModel)Page.Current).Selected!.RuleId);

        var services = Section<ServicesViewModel>();
        await ui.DrawAsync("quality-services");
        Assert.Equal(["basket", "billing"], services.Rows.Select(r => r.Name).Order());
        var map = ui.Find<HeatmapView>();
        Assert.False(string.IsNullOrEmpty(UIElementAutomationPeer.CreatePeerForElement(map).GetName()));
        services.Cell = new HeatCell(0, services.Rows[0].Values.Skip(1).ToList().FindIndex(v => v is < 90) + 1);
        Assert.NotEmpty(services.Findings);
        services.OpenCellCommand.Execute(null);
        var findings = Assert.IsType<QualityFindingsViewModel>(Page.Current);
        Assert.Equal(services.Rows[0].Name, findings.Service);

        var schema = Section<SchemaViewModel>();
        var quantity = schema.Fields.Single(f => f.Path == "quantity");
        Assert.Equal("Types differ", quantity.Remark);
        schema.Selected = quantity;
        Assert.Equal(2, schema.Types.Count);
        Assert.Equal(2, schema.FieldServices.Count);
        await ui.DrawAsync("quality-schema");
        schema.Text = "zzz";
        await WaitAsync(() => schema.HasNoFields);
        schema.Text = string.Empty;
    });

    [Fact]
    public Task Noise_and_its_cost_are_estimated_with_the_prices_of_the_user() => WithLogsAsync(async (_, _) =>
    {
        await AnalyzeAsync();
        var volume = Section<VolumeViewModel>();
        Assert.Equal(2, volume.Services.Count);
        var polling = volume.Templates.Single(t => t.Text.Contains("Polling the queue"));
        Assert.True(polling.Records > 300);
        Assert.Null(volume.Estimate);

        volume.IngestPrice = "0.5";
        volume.StoragePrice = "0.03";
        await WaitAsync(() => volume.Estimate is not null);
        Assert.NotEmpty(volume.Estimate!.Assumptions);
        polling.IsSelected = true;
        Assert.False(string.IsNullOrEmpty(volume.SavingText));
        await ui.DrawAsync("quality-volume");
        volume.IngestPrice = "a lot";
        await WaitAsync(() => volume.CostProblem is not null);
        volume.IngestPrice = volume.StoragePrice = string.Empty;
        volume.Measure = volume.Measures[1];
        Assert.Equal(2, volume.Services.Count);
        volume.Measure = volume.Measures[0];
        volume.OpenServiceCommand.Execute(volume.Services[0].Key ?? volume.Services[0].Name);
        Assert.IsType<ServicesViewModel>(Page.Current);
    });

    [Fact]
    public Task Recommendations_follow_the_chosen_library() => WithLogsAsync(async (_, _) =>
    {
        await AnalyzeAsync();
        var page = Section<RecommendationsViewModel>();
        Assert.NotEmpty(page.Items);
        Assert.Equal(Enumerable.Range(1, page.Items.Count), page.Items.Select(i => i.Rank));
        foreach (var framework in page.Frameworks)
        {
            page.Framework = framework;
            var example = page.Items.First(i => i.Detail.Examples.Count > 0);
            page.Selected = example;
            Assert.Equal(framework, example.Detail.SelectedExample!.Framework);
        }

        await ui.DrawAsync("quality-recommendations");
        page.Framework = page.Frameworks[0];
        page.OpenFindingCommand.Execute(page.Items[0]);
        Assert.IsType<QualityFindingsViewModel>(Page.Current);
    });

    [Theory]
    [InlineData(QualityCompareKind.Sources)]
    [InlineData(QualityCompareKind.Versions)]
    [InlineData(QualityCompareKind.Services)]
    [InlineData(QualityCompareKind.Periods)]
    public Task Two_parts_of_the_logs_are_compared(QualityCompareKind kind) => WithLogsAsync(async (before, after) =>
    {
        Tick(before, after);
        await AnalyzeAsync();
        var page = Section<QualityCompareViewModel>();
        page.SelectedKind = page.Kinds.Single(k => k.Kind == kind);
        var middle = QualityLogs.Start.AddSeconds(QualityLogs.Records * 1.5);
        (page.FirstFrom, page.FirstTo, page.SecondFrom, page.SecondTo) = (QualityFormat.Time(QualityLogs.Start), QualityFormat.Time(middle), QualityFormat.Time(middle), QualityFormat.Time(middle.AddHours(1)));
        (page.FirstSource, page.SecondSource) = (page.Sources.Single(s => s.Id == before.Id), page.Sources.Single(s => s.Id == after.Id));
        (page.FirstVersion, page.SecondVersion) = ("1.4.0", "2.0.0");
        (page.FirstService, page.SecondService) = ("billing", "basket");
        await page.CompareCommand.ExecuteAsync(null);
        Assert.True(page.StatusKind == StatusKind.Success, page.Status);
        Assert.NotEmpty(page.Changes);
        await ui.DrawAsync("quality-compare-" + kind.ToString().ToLowerInvariant());
        if (kind is QualityCompareKind.Sources or QualityCompareKind.Versions)
        {
            Assert.True(page.Comparison!.ScoreChange > 5, $"{page.Comparison.ScoreChange}");
            Assert.Contains(page.Changes, c => c.Change.Kind == RuleChangeKind.Resolved);
            Assert.Equal(QualityLogs.Records, page.Comparison.Before.Records);
            Assert.Equal(QualityLogs.Records, page.Comparison.After.Records);
        }
        else if (kind == QualityCompareKind.Periods)
        {
            Assert.Equal(QualityLogs.Records * 2, page.Comparison!.Before.Records + page.Comparison.After.Records);
        }

        // Entering the same thing twice is explained and leaves the result alone.
        (page.FirstSource, page.FirstVersion, page.FirstService, page.FirstFrom) = (page.SecondSource, page.SecondVersion, page.SecondService, page.FirstTo);
        await page.CompareCommand.ExecuteAsync(null);
        Assert.Equal(StatusKind.Error, page.StatusKind);
        Assert.NotNull(page.Comparison);
    });

    [Fact]
    public Task Results_are_saved_compared_reopened_and_deleted() => WithLogsAsync(async (before, after) =>
    {
        await AnalyzeAsync();
        var score = Page.Store.Analysis!.Score.Value;
        var page = Section<QualityCompareViewModel>();
        await page.Loading;
        ui.Dialogs.Prompt("Save result", Arg.Any<string>(), Arg.Any<string?>()).Returns("Before the change");
        await page.SaveCurrentCommand.ExecuteAsync(null);
        var saved = Assert.Single(page.Saved);
        Assert.Equal("Before the change", saved.Info.Name);

        // Nothing of the records is in the saved result.
        var stored = await ui.Get<IQualitySnapshotStore>().GetAsync(saved.Info.Id, CancellationToken.None);
        AssertNoSecret(System.Text.Json.JsonSerializer.Serialize(stored));
        Assert.All(stored!.Analysis.Rules, r => Assert.All(r.Evidence, e => Assert.True(string.IsNullOrEmpty(e.Text))));

        Tick(after);
        await AnalyzeAsync();
        page.SelectedKind = page.Kinds[0];
        page.FirstResult = page.Results.Single(r => r.Info is not null);
        page.SecondResult = page.Results.Single(r => r.Info is null);
        await page.CompareCommand.ExecuteAsync(null);
        Assert.True(page.StatusKind == StatusKind.Success, page.Status);
        Assert.True(page.Comparison!.ScoreChange > 5);
        await ui.DrawAsync("quality-compare-results");
        page.OpenChangeCommand.Execute(page.Changes[0]);
        Assert.IsType<QualityFindingsViewModel>(Page.Current);

        // A saved result opens on all sections, also when nothing was analyzed before.
        Page.Store.Clear();
        Page.State = QualityPageState.Ready;
        Page.Current = page;
        await page.ShowSavedCommand.ExecuteAsync(page.Saved[0]);
        Assert.IsType<OverviewViewModel>(Page.Current);
        Assert.True(Page.IsSectionVisible);
        Assert.Equal(score, Page.Store.Analysis!.Score.Value);
        await ui.DrawAsync("quality-saved");

        Page.Current = page;
        page.MaxCount = "none";
        await page.SaveRetentionCommand.ExecuteAsync(null);
        Assert.Contains("1 to 1,000", page.SavedMessage);
        (page.MaxCount, page.MaxDays) = ("5", "90");
        await page.SaveRetentionCommand.ExecuteAsync(null);
        Assert.Equal(new SnapshotRetention(5, 90), Session.Workspace.Quality.Retention);

        page.Saved[0].IsMarked = true;
        ui.Dialogs.Confirm("Delete saved results", Arg.Any<string>()).Returns(false);
        await page.DeleteMarkedCommand.ExecuteAsync(null);
        Assert.Single(page.Saved);
        ui.Dialogs.Confirm("Delete saved results", Arg.Any<string>()).Returns(true);
        await page.DeleteMarkedCommand.ExecuteAsync(null);
        Assert.Empty(page.Saved);
    });

    [Fact]
    public Task A_profile_is_copied_changed_checked_shared_and_restored() => WithLogsAsync(async (_, _) =>
    {
        await AnalyzeAsync();
        var points = Page.Store.Analysis!.Score.Value;
        var page = Section<QualityProfilesViewModel>();
        Assert.Equal(10, page.Profiles.Count);
        Assert.False(page.Editor!.IsEditable);
        Assert.Equal(30, page.EvidenceLimit);
        page.EvidenceLimit = 120;
        Assert.Equal(120, Session.Workspace.Quality.EvidenceLimit);
        await page.CopyCommand.ExecuteAsync(null);
        Assert.Equal(11, page.Profiles.Count);
        var editor = page.Editor!;
        Assert.True(editor.IsEditable);
        for (var tab = 0; tab < 6; tab++)
        {
            page.Tab = tab;
            editor.SelectedRule ??= editor.Rules[0];
            await ui.DrawAsync($"quality-profile-{tab}");
        }

        // A wrong value is explained and nothing is saved.
        var sample = editor.MinimumSample;
        editor.MinimumSample = "many";
        await page.SaveCommand.ExecuteAsync(null);
        Assert.NotEmpty(page.Problems);
        editor.MinimumSample = sample;
        editor.AddPatternCommand.Execute(null);
        editor.Patterns[0].Name = "Broken";
        editor.Patterns[0].Pattern = "(";
        await page.SaveCommand.ExecuteAsync(null);
        Assert.NotEmpty(page.Problems);
        editor.Patterns[0].DeleteCommand.Execute(null);

        // Other weights judge the same analysis again, without reading.
        editor.Name = "Shop";
        editor.Weights.Single(w => w.Category == QualityCategory.Security).Value = "0";
        Assert.True(editor.IsModified);
        await page.SaveCommand.ExecuteAsync(null);
        Assert.True(page.Problems.Count == 0, string.Join(" ", page.Problems));
        await page.UseCommand.ExecuteAsync(null);
        await WaitAsync(() => Page.Store.Analysis!.ProfileName == "Shop");
        Assert.NotEqual(points, Page.Store.Analysis!.Score.Value);
        Assert.Null(Page.Outdated);

        // Another list of confidential fields needs the records again.
        page.Editor!.SensitiveFields = "quantity";
        await page.SaveCommand.ExecuteAsync(null);
        await WaitAsync(() => Page.Outdated is not null);
        await AnalyzeAsync();
        Assert.Null(Page.Outdated);

        var file = Path.Combine(ui.WorkingDirectory, "shop.quality.json");
        ui.Dialogs.SaveFile("Export profile", Arg.Any<string>(), Arg.Any<string>()).Returns(file);
        ui.Dialogs.OpenFile("Import profiles", Arg.Any<string>()).Returns(file);
        await page.ExportCommand.ExecuteAsync(null);
        await page.ImportCommand.ExecuteAsync(null);
        Assert.Equal(12, page.Profiles.Count);
        Assert.Equal(2, page.Profiles.Count(p => p.Name.StartsWith("Shop", StringComparison.Ordinal)));
        await File.WriteAllTextAsync(file, """{ "format": "something else" }""");
        await page.ImportCommand.ExecuteAsync(null);
        Assert.Equal(12, page.Profiles.Count);
        Assert.NotEmpty(page.Problems);

        page.Selected = page.Profiles.Single(p => p.Name == "Shop");
        ui.Dialogs.Confirm("Restore defaults", Arg.Any<string>()).Returns(true);
        await page.RestoreCommand.ExecuteAsync(null);
        Assert.Empty(page.Editor!.SensitiveFields);
        ui.Dialogs.Confirm("Delete profile", Arg.Any<string>()).Returns(true);
        await page.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(11, page.Profiles.Count);
        Assert.Equal("General Purpose", Page.SelectedProfile!.Name);
    });

    [Fact]
    public Task Scopes_choose_the_records() => WithLogsAsync(async (before, after) =>
    {
        // A tick in the side panel changes the name of the scope at once.
        Tick(before, after);
        Assert.Contains("(2)", Page.Scope.SelectedScope!.Name);
        Page.Scope.Version = "2.0.0";
        await AnalyzeAsync();
        Assert.Equal(QualityLogs.Records, Page.Store.Analysis!.Records);
        Page.Scope.Version = string.Empty;
        Page.Scope.Service = "billing";
        await AnalyzeAsync();
        Assert.Equal(QualityLogs.Records * 2 / 3, Page.Store.Analysis!.Records);
        Page.Scope.Service = string.Empty;

        Page.Scope.TimeRange = "custom";
        Page.Scope.From = QualityFormat.Time(QualityLogs.Start);
        Page.Scope.To = QualityFormat.Time(QualityLogs.Start.AddSeconds(299));
        await AnalyzeAsync();
        Assert.Equal(200, Page.Store.Analysis!.Records);
        Page.Scope.To = "tomorrow-ish";
        await Page.AnalyzeCommand.ExecuteAsync(null);
        Assert.Equal(StatusKind.Warning, Page.StatusKind);
        Page.Scope.TimeRange = "all";

        Page.Scope.SelectedMode = Page.Scope.Modes.Single(m => m.Mode == QualityMode.Quick);
        Page.Scope.QuickRecords = 100;
        await AnalyzeAsync();
        Assert.Equal(200, Page.Store.Analysis!.Records);
        Assert.Contains(Page.Store.Analysis.Limitations, l => l.Contains("only the first 100 records"));
        Page.Scope.SelectedMode = Page.Scope.Modes.Single(m => m.Mode == QualityMode.Sample);
        Page.Scope.SamplePercent = 50;
        await AnalyzeAsync();
        Assert.InRange(Page.Store.Analysis!.Records, 1, (QualityLogs.Records * 2) - 1);
        await ui.DrawAsync("quality-sample");

        // Nothing is ticked.
        Tick();
        Page.Store.Clear();
        await Page.AnalyzeCommand.ExecuteAsync(null);
        Assert.True(Page.HasNoRecords);
        Assert.Contains("No source", Page.StateReason);
        Page.Current = Page.Sections[0];
        await ui.DrawAsync("quality-no-source");
    });

    [Fact]
    public Task Other_pages_pass_their_records_on() => WithLogsAsync(async (before, _) =>
    {
        ui.Main.GoExplorerCommand.Execute(null);
        var explorer = ui.Main.Explorer;
        await explorer.SearchCommand.ExecuteAsync(null);
        await explorer.AnalyzeQualityCommand.ExecuteAsync(explorer.Entries.Take(40).ToList());
        Assert.Same(Page, ui.Main.CurrentPage);
        Assert.Equal(40, Page.Store.Analysis!.Records);
        Assert.StartsWith("Selected records", Page.Store.Analysis.Scope.Description);

        await explorer.AnalyzeQualityCommand.ExecuteAsync(null);
        Assert.Equal(explorer.Entries.Count, Page.Store.Analysis!.Records);

        ui.Main.GoQueryCommand.Execute(null);
        var query = ui.Get<QueryViewModel>();
        var text = query.Text;
        query.Text = "FROM all_sources\nWHERE level = \"Error\"";
        await query.RunCommand.ExecuteAsync(null);
        var rows = query.Rows.Count;
        Assert.True(rows > 0, query.Status);
        await query.AnalyzeQualityCommand.ExecuteAsync(null);
        Assert.Equal(rows, Page.Store.Analysis!.Records);

        // The investigation report offers the result.
        var report = ui.Get<ReportViewModel>();
        Assert.Contains("LDQL", report.QualityText);
        var path = Path.Combine(ui.WorkingDirectory, "with-quality.html");
        ui.Dialogs.SaveFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Is<string>(n => n.EndsWith(".html"))).Returns(path);
        await report.SaveHtmlCommand.ExecuteAsync(null);
        var html = await File.ReadAllTextAsync(path);
        Assert.Contains("Log quality findings", html);
        AssertNoSecret(html);
        query.Text = text;
        await explorer.SearchCommand.ExecuteAsync(null);
    });

    [Fact]
    public Task The_live_tail_is_analyzed_while_records_arrive() => WithLogsAsync(async (before, _) =>
    {
        Page.Scope.Select(QualityScopeKind.LiveTail);
        Page.Current = Page.Sections[0];
        var running = Page.AnalyzeCommand.ExecuteAsync(null);
        await WaitAsync(() => ui.Main.Explorer.IsTailing);
        await Task.Delay(800);
        var file = Path.Combine(Session.Sources.Single(s => s.Id == before.Id).Details);
        var lines = File.ReadAllLines(file).Take(150).ToArray();
        await File.AppendAllLinesAsync(file, lines);

        // The end of the file and what was written since.
        await WaitAsync(() => Page.Store.Analysis is { Records: 350 });
        Assert.True(Page.IsRunning);
        await ui.DrawAsync("quality-live");
        Page.AnalyzeCancelCommand.Execute(null);
        await running;
        Assert.False(Page.IsRunning);
        Assert.False(ui.Main.Explorer.IsTailing);
        Assert.False(ui.Get<LiveRecords>().IsWanted);
        Assert.Equal(350, Page.Store.Analysis!.Records);
        Assert.False(Page.Store.IsPreview);
        await ui.Main.Explorer.SearchCommand.ExecuteAsync(null);
    });

    [Fact]
    public Task Cancelling_keeps_the_earlier_result() => WithLogsAsync(async (_, _) =>
    {
        await AnalyzeAsync();
        var first = Page.Store.Analysis;
        var running = Page.AnalyzeCommand.ExecuteAsync(null);
        Page.AnalyzeCancelCommand.Execute(null);
        await running;
        Assert.False(Page.IsRunning);
        Assert.NotNull(Page.Store.Analysis);
        Assert.Equal(StatusKind.Warning, Page.StatusKind);
        Assert.Equal(first!.Rules.Count, Page.Store.Analysis!.Rules.Count);
    });

    [Fact]
    public Task The_page_fits_small_and_light_windows_and_remembers_its_layout() => WithLogsAsync(async (before, after) =>
    {
        Tick(before, after);
        await AnalyzeAsync();
        var theme = ui.Get<ThemeService>();
        try
        {
            foreach (var (name, width, height, light) in new[] { ("small", 1024.0, 700.0, false), ("light", 1500.0, 940.0, true), ("wide", 2200.0, 1200.0, false) })
            {
                ui.Resize(width, height);
                theme.Apply(light ? AppTheme.Light : AppTheme.Dark);
                foreach (var section in Page.Sections)
                {
                    Page.Current = section;
                    await ui.DrawAsync($"quality-{name}-{section.Section.ToString().ToLowerInvariant()}");
                }
            }
        }
        finally
        {
            theme.Apply(AppTheme.Dark);
            ui.Resize(1500, 940);
        }

        var findings = Section<QualityFindingsViewModel>();
        findings.DetailWidth = 512;
        await Task.Delay(900);
        Assert.Equal(512, Session.Workspace.View.Quality.DetailWidths[nameof(QualitySection.Findings)]);
        Assert.Equal(nameof(QualitySection.Findings), Session.Workspace.View.Quality.Section);
    });

    [Fact]
    public Task Charts_work_with_the_keyboard_and_describe_themselves() => WithLogsAsync(async (_, _) =>
    {
        await AnalyzeAsync();
        Section<OverviewViewModel>();
        await ui.DrawAsync("quality-overview");
        var bars = ui.FindAll<BarListView>().Where(b => b.IsVisible && b.Items.Count > 0).ToList();
        Assert.True(bars.Count >= 2);
        Assert.All(bars, b =>
        {
            var name = UIElementAutomationPeer.CreatePeerForElement(b).GetName();
            Assert.Contains(b.Items[0].Name, name);
        });
        Assert.All(ui.FindAll<ComboBox>().Where(c => c.IsVisible && c.DataContext is QualityScopeViewModel), c => Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(c))));
    });

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition(), "The expected state was not reached.");
    }
}
