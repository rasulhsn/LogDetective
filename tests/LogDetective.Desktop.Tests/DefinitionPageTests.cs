using System.IO;
using LogDetective.Application.Sequences;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.ViewModels.Builder;
using LogDetective.Desktop.ViewModels.Definitions;
using LogDetective.Domain.Parsing;
using NSubstitute;

namespace LogDetective.Desktop.Tests;

[Collection("ui")]
public class DefinitionPageTests(UiHost ui)
{
    private WorkspaceSession Session => ui.Get<WorkspaceSession>();

    private DefinitionsViewModel Open(DefinitionListViewModel list)
    {
        ui.Main.GoDefinitionsCommand.Execute(null);
        var page = ui.Get<DefinitionsViewModel>();
        page.Selected = list;
        return page;
    }

    [Fact]
    public Task Parser_format_is_tried_on_a_sample_and_offered_to_file_sources() => ui.RunAsync(async () =>
    {
        var list = ui.Get<ParserProfilesViewModel>();
        Open(list);
        list.NewCommand.Execute(null);
        var item = (ParserProfileItem)list.Selected!;
        item.Name = "Shop format";
        item.Pattern = @"^(?<timestamp>\S+ \S+) (?<lvl>\w) (?<service>\S+): (?<message>.*)$";
        item.AddFieldCommand.Execute(null);
        item.Fields[0].Source = "lvl";
        item.Fields[0].Target = "level";
        item.Levels = "E = Error\nW = Warning";
        item.TimestampFormats = "dd.MM.yyyy HH:mm:ss";
        item.Sample = "01.12.2026 10:00:00 E orders: payment failed\nat Shop.Pay()\n01.12.2026 10:00:01 W orders: retrying";
        item.ShowPreview();
        await ui.DrawAsync("definitions-parser");
        Assert.Equal(2, item.PreviewRecords.Count);
        Assert.Equal(("orders", Domain.Logs.LogSeverity.Error), (item.PreviewRecords[0].ServiceName, item.PreviewRecords[0].Severity));
        Assert.Contains("0 not understood, 0 without", item.PreviewStatus);
        Assert.True(item.IsModified);

        await list.SaveCommand.ExecuteAsync(null);
        Assert.False(item.IsModified);
        Assert.Contains(Session.Workspace.ParserProfiles, p => p is { Name: "Shop format", Kind: ParserProfileKind.Regex });

        item.Pattern = "(";
        await list.SaveCommand.ExecuteAsync(null);
        Assert.NotEmpty(item.Problems);
        list.RevertCommand.Execute(null);
        Assert.StartsWith("^", ((ParserProfileItem)list.Selected!).Pattern);
    });

    [Fact]
    public Task Virtual_field_can_be_used_in_a_query() => ui.RunAsync(async () =>
    {
        var list = ui.Get<VirtualFieldsViewModel>();
        Open(list);
        list.NewCommand.Execute(null);
        var item = (VirtualFieldItem)list.Selected!;
        item.Name = "short_service";
        item.Expression = "upper(service)";
        await list.SaveCommand.ExecuteAsync(null);
        Assert.Equal(StatusKind.Success, list.StatusKind);
        await ui.DrawAsync("definitions-field");
        ui.Main.GoQueryCommand.Execute(null);
        var query = ui.Get<QueryViewModel>();
        await query.OpenAsync("FROM all_sources WHERE short_service = \"ORDERS\" GROUP BY short_service", run: true);
        Assert.Equal("ORDERS", Assert.Single(query.Rows).Values[0]);
    });

    [Fact]
    public Task Rules_are_edited_tried_exported_and_imported() => ui.RunAsync(async () =>
    {
        var list = ui.Get<CorrelationRulesViewModel>();
        Open(list);
        Assert.Equal(3, list.Items.Count(i => i.Name is "Trace ID" or "Parent span" or "Correlation ID"));
        list.Selected = list.Items.First(i => i.Name == "Parent span");
        await ui.DrawAsync("definitions-rule-directed");
        list.NewCommand.Execute(null);
        var item = (CorrelationRuleItem)list.Selected!;
        item.Name = "Same trace, any source";
        item.Parts[0].Fields[0].Expression = "trace_id";
        item.Weight = 0.5;
        item.Window = "5m";
        await item.TryCommand.ExecuteAsync(null);
        Assert.Contains("groups of 2 or more", item.TryResult);
        await list.SaveCommand.ExecuteAsync(null);
        await ui.DrawAsync("definitions-rule");

        var path = Path.Combine(ui.WorkingDirectory, "rules.json");
        ui.Dialogs.SaveFile(default!, default!, default!).ReturnsForAnyArgs(path);
        ui.Dialogs.OpenFile(default!, default!).ReturnsForAnyArgs(path);
        await list.ExportCommand.ExecuteAsync(null);
        var before = Session.Workspace.CorrelationRules.Count;
        await list.ImportCommand.ExecuteAsync(null);
        Assert.Equal(before * 2, Session.Workspace.CorrelationRules.Count);
        Assert.Equal(before * 2, Session.Workspace.CorrelationRules.Select(r => r.Id).Distinct().Count());

        ui.Dialogs.Confirm(default!, default!).ReturnsForAnyArgs(true);
        while (Session.Workspace.CorrelationRules.Count > 3)
        {
            list.Selected = list.Items[^1];
            await list.DeleteCommand.ExecuteAsync(null);
        }

        Assert.Equal(3, list.Items.Count);
    });

    [Fact]
    public Task Detection_rule_shows_its_errors() => ui.RunAsync(async () =>
    {
        var list = ui.Get<DetectionRulesViewModel>();
        Open(list);
        list.NewCommand.Execute(null);
        var item = (DetectionRuleItem)list.Selected!;
        await ui.DrawAsync("definitions-detection");
        item.Query = "FROM all_sources WHERE levl >=";
        await list.SaveCommand.ExecuteAsync(null);
        Assert.NotEmpty(item.Problems);
        list.RevertCommand.Execute(null);
        Assert.DoesNotContain(item, list.Items);
    });

    [Fact]
    public Task Pattern_finds_incomplete_processes_and_keeps_versions() => ui.RunAsync(async () =>
    {
        ui.Main.GoPatternsCommand.Execute(null);
        var page = ui.Get<PatternsViewModel>();
        page.UseTemplateCommand.Execute(page.Templates[0]);
        var item = (SequencePatternItem)page.Selected!;
        item.Name = "Order";
        SetText(item.Clause.Steps.Steps[0], "received");
        SetText(item.Clause.Steps.Steps[1], "shipped");
        item.Clause.Within = "5m";
        await page.RunCommand.ExecuteAsync(null);
        page.SelectedMatch = page.Matches.FirstOrDefault(m => m.Match.Outcome != SequenceOutcome.Complete);
        await ui.DrawAsync("patterns");
        Assert.True(page.StatusKind == StatusKind.Success, page.Status);
        Assert.Equal(60, page.Matches.Count);
        Assert.NotNull(page.MatchDetail);
        page.SelectedOutcome = page.Outcomes.First(o => o.Outcome == "Complete");
        Assert.Equal(page.SelectedOutcome.Count, page.Matches.Count);

        await page.SaveCommand.ExecuteAsync(null);
        item.Clause.Within = "9m";
        await page.SaveCommand.ExecuteAsync(null);
        Assert.Equal(2, Session.Workspace.SequencePatterns.Single(p => p.Name == "Order").Version);
        item.RestoreCommand.Execute(item.History[0]);
        Assert.Equal("5m", item.Clause.Within);

        await page.RunOnLoadedCommand.ExecuteAsync(null);
        Assert.NotEmpty(page.Matches);
        page.IsLive = true;
        Assert.False(page.IsLive);

        static void SetText(StepViewModel step, string text) => ((ConditionRowViewModel)((EventStepViewModel)step).Condition.Items[0]).Value = text;
    });

    [Fact]
    public Task Masking_is_configured_with_a_preview() => ui.RunAsync(async () =>
    {
        ui.Main.GoSettingsCommand.Execute(null);
        var page = ui.Get<SettingsViewModel>();
        Assert.DoesNotContain("anna@", page.Masking.Preview);
        Assert.DoesNotContain("Winter2026", page.Masking.Preview);
        await ui.DrawAsync("settings");
        page.Masking.AddRuleCommand.Execute(null);
        page.Masking.CustomRules[0].Pattern = "(";
        await page.SaveCommand.ExecuteAsync(null);
        Assert.Equal(StatusKind.Error, page.StatusKind);

        page.Masking.CustomRules[0].Pattern = @"ORD-\d+";
        page.Masking.IsMaskingEnabled = true;
        await page.SaveCommand.ExecuteAsync(null);
        ui.Main.GoExplorerCommand.Execute(null);
        await ui.Main.Explorer.SearchCommand.ExecuteAsync(null);
        Assert.DoesNotContain(ui.Main.Explorer.Entries, e => e.Body.Contains("ORD-"));

        page.OnNavigatedTo();
        page.Masking.IsMaskingEnabled = false;
        page.Masking.CustomRules.Clear();
        await page.SaveCommand.ExecuteAsync(null);
        await ui.Main.Explorer.SearchCommand.ExecuteAsync(null);
    });
}
