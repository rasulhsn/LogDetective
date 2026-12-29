using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using LogDetective.Application.Remote;
using LogDetective.Application.Sequences;
using LogDetective.Application.Settings;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.ViewModels.Builder;
using LogDetective.Desktop.ViewModels.Definitions;
using LogDetective.Desktop.ViewModels.Investigation;
using LogDetective.Desktop.ViewModels.Quality;
using LogDetective.Desktop.ViewModels.Remote;
using LogDetective.Desktop.Views;
using LogDetective.Domain.Analysis;
using LogDetective.Infrastructure.Tests.Remote;
using NSubstitute;

namespace LogDetective.Desktop.Tests;

/// <summary>
/// Draws the pictures of the documentation and the website from the sample logs. Not a check of a function, so it runs only
/// when LOGDETECTIVE_PICTURES names the folder for the pictures.
/// </summary>
[Collection("ui")]
public class ScreenshotTests(UiHost ui)
{
    private const double Scale = 1.5;

    private static readonly string? Folder = Environment.GetEnvironmentVariable("LOGDETECTIVE_PICTURES");

    private sealed class PictureFactAttribute : FactAttribute
    {
        public PictureFactAttribute() => Skip = string.IsNullOrEmpty(Folder) ? "LOGDETECTIVE_PICTURES is not set." : null;
    }

    [PictureFact]
    public Task Pictures_of_all_pages() => ui.RunAsync(async () =>
    {
        ui.Resize(1500, 900);
        await UseSeparateSourcesAsync();
        await SearchAsync();

        await SaveAsync("log-explorer-light", AppTheme.Light, SelectFailure);
        await SaveAsync("log-explorer", AppTheme.Dark, SelectFailure);
        ui.Main.QuickAccess.OpenCommand.Execute(null);
        ui.Main.QuickAccess.Text = "e";
        await SaveAsync("quick-access");
        ui.Main.QuickAccess.CloseCommand.Execute(null);

        ui.Main.GoErrorsCommand.Execute(null);
        await SaveAsync("error-analysis");
        ui.Main.GoAnalyticsCommand.Execute(null);
        await SaveAsync("analytics");
        ui.Main.GoComparisonCommand.Execute(null);
        var comparison = ui.Get<ComparisonViewModel>();
        comparison.SourceA = comparison.SourceOptions.First(o => o.DisplayName.StartsWith("payments", StringComparison.Ordinal));
        comparison.SourceB = comparison.SourceOptions.First(o => o.DisplayName.StartsWith("shipping", StringComparison.Ordinal));
        while (comparison.IsComparing)
        {
            await Task.Delay(20);
        }

        await SaveAsync("compare");
        ui.Main.GoCorrelationCommand.Execute(null);
        await ui.Get<CorrelationViewModel>().SearchForAsync("ORD-1004");
        ui.Get<CorrelationViewModel>().SelectedRow = ui.Get<CorrelationViewModel>().Timeline[^1];
        await SaveAsync("correlation");

        await QueryAsync();
        await PatternAsync();
        await ParserAsync();

        ui.Main.GoFindingsCommand.Execute(null);
        var findings = ui.Get<FindingsViewModel>();
        await (findings.AnalyzeCommand.ExecutionTask ?? Task.CompletedTask);
        findings.Selected = findings.Findings.First(f => f.Finding.DetectorId == "retry-storm");
        findings.SelectedEntry = findings.Selected.Finding.Evidence[0];
        await SaveAsync("findings");

        ui.Main.GoReportCommand.Execute(null);
        ui.Get<ReportViewModel>().Title = "Orders that were not paid";
        ui.Get<ReportViewModel>().Summary = "The payment service did not answer some orders in time. Next step: check the log of the payment gateway.";
        await SaveAsync("report");
        ui.Main.GoSourcesCommand.Execute(null);
        var sources = ui.Get<SourceManagerViewModel>();
        await sources.AddSourceCommand.ExecuteAsync(sources.SourceTypes.First(t => t.Key == "postgresql"));
        await SaveAsync("sources");
        ui.Main.GoSettingsCommand.Execute(null);
        await SaveAsync("settings");

        await ui.Main.Session.RemoveSourceAsync(sources.Selected!.Source);
        await InvestigateAsync();
    });

    /// <summary>The sample logs, as if the clock of the payment service were 2.4 seconds fast.</summary>
    [PictureFact]
    public Task Picture_of_the_clocks() => ui.RunAsync(async () =>
    {
        ui.Resize(1500, 900);
        await UseSeparateSourcesAsync();
        await SearchAsync();
        var results = ui.Get<ResultsStore>();
        results.Load(results.Entries.Select(e => ClockPageTests.Shift(e, "payments", TimeSpan.FromMilliseconds(2400))).ToList(), ResultAccuracy.ExactLocal, null);
        ui.Main.GoClocksCommand.Execute(null);
        await ui.Get<ClockAnalysisViewModel>().EnsureAnalyzedAsync();
        await Task.Delay(300);
        await SaveAsync("clock-analysis");
    });

    [PictureFact]
    public Task Pictures_of_the_log_quality() => ui.RunAsync(async () =>
    {
        ui.Resize(1500, 900);
        var session = ui.Main.Session;
        foreach (var old in session.Sources.ToList())
        {
            await session.RemoveSourceAsync(old.Source);
        }

        var folder = Path.Combine(ui.WorkingDirectory, "pictures");
        await session.AddFilesAsync([QualityLogs.WriteOld(folder)], includeRotated: false);
        ui.Main.GoQualityCommand.Execute(null);
        var page = ui.Get<LogQualityViewModel>();
        page.Scope.Select(QualityScopeKind.SelectedSources);
        await page.AnalyzeCommand.ExecuteAsync(null);
        await SaveAsync("log-quality");

        var findings = page.Sections.OfType<QualityFindingsViewModel>().Single();
        page.Current = findings;
        findings.Selected = findings.Rows.First(r => r.Outcome.Category == LogDetective.Domain.Quality.QualityCategory.Errors);
        await SaveAsync("log-quality-findings");

        page.Current = page.Compare;
        await page.Compare.Loading;
        ui.Dialogs.Prompt("Save result", Arg.Any<string>(), Arg.Any<string?>()).Returns("Version 1.4.0");
        await page.Compare.SaveCurrentCommand.ExecuteAsync(null);
        await session.RemoveSourceAsync(session.Sources[0].Source);
        await session.AddFilesAsync([QualityLogs.WriteNew(folder)], includeRotated: false);
        await page.AnalyzeCommand.ExecuteAsync(null);
        page.Current = page.Compare;
        page.Compare.SelectedKind = page.Compare.Kinds[0];
        page.Compare.FirstResult = page.Compare.Results.Single(r => r.Info is not null);
        page.Compare.SecondResult = page.Compare.Results.Single(r => r.Info is null);
        await page.Compare.CompareCommand.ExecuteAsync(null);
        await SaveAsync("log-quality-compare");
    });

    /// <summary>The wizard with a real SSH server that runs inside the test.</summary>
    [PictureFact]
    public Task Picture_of_the_remote_files() => ui.RunAsync(async () =>
    {
        using var server = new TestSftpServer();
        var start = new DateTimeOffset(2026, 12, 28, 6, 0, 0, TimeSpan.Zero);
        foreach (var (name, lines) in new[] { ("orders.log", 90_000), ("orders.log.1", 140_000), ("payments.log", 60_000), ("shipping.log", 25_000) })
        {
            server.Files.Write("/var/log/shop/" + name, string.Concat(Enumerable.Range(0, lines).Select(i =>
                $"{start.AddMilliseconds(i * 700):yyyy-MM-dd HH:mm:ss.fff} [{(i % 97 == 0 ? "WRN" : "INF")}] {name.Split('.')[0]} - {(i % 97 == 0 ? "Slow answer for" : "Processed")} ORD-{1000 + (i / 3)}\n")));
        }

        server.Files.Write("/var/log/nginx/access.log", "-");
        await using var wizard = new RemoteWizardViewModel(
            ui.Get<RemoteConnections>(), ui.Get<IRemoteProfileStore>(), ui.Get<RemoteSessionPool>(), ui.Get<IRemotePreviewer>(), ui.Dialogs, TimeProvider.System, null);
        var window = ui.OpenPage("Add remote files (SSH/SFTP)", wizard);
        try
        {
            await wizard.StartAsync();
            (wizard.Form.Host, wizard.Form.Port, wizard.Form.UserName, wizard.Form.Name, wizard.Form.InitialDirectory) = ("127.0.0.1", server.Port.ToString(), TestSftpServer.User, "Shop server", "/var/log/shop");
            await wizard.NextCommand.ExecuteAsync(null);
            wizard.Form.Secret = TestSftpServer.Password;
            await wizard.NextCommand.ExecuteAsync(null);
            wizard.Host.IsCompared = true;
            await wizard.Host.TrustCommand.ExecuteAsync(null);
            var explorer = wizard.Explorer;
            explorer.Entries[0].IsChosen = explorer.Entries[2].IsChosen = true;
            explorer.Selected = explorer.Entries[0];
            for (var i = 0; i < 200 && (explorer.Preview?.Text is null || !explorer.Tree[0].IsLoaded); i++)
            {
                await Task.Delay(50);
            }

            await ui.SaveAsync(Path.Combine(Folder!, "remote-files.png"), Scale, window);
        }
        finally
        {
            window.Close();
        }
    });

    private async Task InvestigateAsync()
    {
        // The views of a transaction are wide.
        await ui.Main.ToggleSidePanelCommand.ExecuteAsync(null);
        ui.Main.GoInvestigationCommand.Execute(null);
        var page = ui.Get<InvestigationViewModel>();
        await (page.AnalyzeCommand.ExecutionTask ?? Task.CompletedTask);
        await SaveAsync("investigate");
        var tabs = ui.Find<InvestigationView>().Tabs;
        page.Trace.SelectedRow = page.Trace.Rows[^1];
        await SaveAsync("investigate");

        tabs.SelectedIndex = 1;
        page.SelectedTransaction = page.Transactions.First(t => t.Transaction.Confirmed.Count(m => m.Entry.Body.StartsWith("Payment started", StringComparison.Ordinal)) == 3);
        await SaveAsync("sequence-diagram");

        tabs.SelectedIndex = 2;
        await SaveAsync("service-map");

        tabs.SelectedIndex = 3;
        await SaveAsync("timeline-3d");

        tabs.SelectedIndex = 4;
        page.Replay.NextErrorCommand.Execute(null);
        page.Replay.SelectedEntry = page.Replay.Recent[0];
        await SaveAsync("time-machine");
        page.Replay.SwitchOffCommand.Execute(null);
        await ui.Main.ToggleSidePanelCommand.ExecuteAsync(null);
    }

    private async Task QueryAsync()
    {
        ui.Main.GoQueryCommand.Execute(null);
        var page = ui.Get<QueryViewModel>();
        await page.OpenAsync("FROM all_sources\nSEQUENCE BY correlation_id WITHIN 10s\n  \"received\" AS received\n  THEN \"Payment completed\" AS paid\n  THEN \"shipped\" AS shipped\n  FIND INCOMPLETE", run: true);
        page.SelectedRow = page.Rows[0];
        page.SelectedStep = page.SequenceDetail!.Steps[0];
        await SaveAsync("ldql");
        await page.OpenAsync("FROM all_sources\nWHERE (service = \"payments\" OR service = \"orders\") AND duration > 50ms\nGROUP BY service, template AGGREGATE max(duration) AS slowest\nORDER BY count DESC", run: true);
        page.IsVisual = true;
        await SaveAsync("query-builder");
        page.IsVisual = false;
    }

    private async Task PatternAsync()
    {
        ui.Main.GoPatternsCommand.Execute(null);
        var page = ui.Get<PatternsViewModel>();
        page.UseTemplateCommand.Execute(page.Templates[0]);
        var item = (SequencePatternItem)page.Selected!;
        item.Name = "Order is shipped";
        SetText(item.Clause.Steps.Steps[0], "received");
        SetText(item.Clause.Steps.Steps[1], "shipped");
        item.Clause.Within = "5m";
        item.Clause.Tolerance = "1s";
        await page.RunCommand.ExecuteAsync(null);
        page.SelectedMatch = page.Matches.First(m => m.Match.Outcome == SequenceOutcome.Incomplete);
        page.SelectedStep = page.MatchDetail!.Steps[0];
        await SaveAsync("patterns");

        static void SetText(StepViewModel step, string text) => ((ConditionRowViewModel)((EventStepViewModel)step).Condition.Items[0]).Value = text;
    }

    private async Task ParserAsync()
    {
        ui.Main.GoDefinitionsCommand.Execute(null);
        var list = ui.Get<ParserProfilesViewModel>();
        ui.Get<DefinitionsViewModel>().Selected = list;
        list.NewCommand.Execute(null);
        var item = (ParserProfileItem)list.Selected!;
        item.Name = "Till software";
        item.Pattern = @"^(?<timestamp>\S+ \S+) (?<lvl>\w) (?<service>\S+): (?<message>.*)$";
        item.AddFieldCommand.Execute(null);
        item.Fields[0].Source = "lvl";
        item.Fields[0].Target = "level";
        item.Levels = "E = Error\nW = Warning";
        item.TimestampFormats = "dd.MM.yyyy HH:mm:ss";
        item.Sample = "01.12.2026 10:00:00 E orders: payment failed\nat Shop.Pay()\n01.12.2026 10:00:01 W orders: retrying";
        item.ShowPreview();
        await SaveAsync("parser-profile");
        list.RevertCommand.Execute(null);
    }

    /// <summary>One source per service, so that pages that compare sources have something to show.</summary>
    private async Task UseSeparateSourcesAsync()
    {
        var session = ui.Main.Session;
        foreach (var old in session.Sources.ToList())
        {
            await session.RemoveSourceAsync(old.Source);
        }

        foreach (var file in ui.LogFiles)
        {
            await session.AddFilesAsync([file], includeRotated: false);
        }

        foreach (var source in session.Sources)
        {
            source.IsSelected = true;
        }
    }

    private async Task SearchAsync()
    {
        ui.Main.GoExplorerCommand.Execute(null);
        await ui.Main.Explorer.SearchCommand.ExecuteAsync(null);
    }

    private void SelectFailure()
    {
        var failure = ui.Main.Explorer.Entries.First(e => e.HasException);
        ui.Main.Explorer.SelectedEntry = failure;
        var grid = ui.FindIn<DataGrid>(ui.Find<LogExplorerView>());
        grid.ScrollIntoView(ui.Main.Explorer.Entries[ui.Main.Explorer.Entries.IndexOf(failure) + 6]);
    }

    private async Task SaveAsync(string name, AppTheme theme = AppTheme.Dark, Action? prepare = null)
    {
        var settings = ui.Get<SettingsState>();
        if (settings.Current.Theme != theme)
        {
            await settings.SaveAsync(settings.Current with { Theme = theme }, CancellationToken.None);
        }

        prepare?.Invoke();
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await ui.SaveAsync(Path.Combine(Folder!, name + ".png"), Scale);
    }
}
