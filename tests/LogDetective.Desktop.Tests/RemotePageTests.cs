using System.IO;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Remote;
using LogDetective.Application.Sources;
using LogDetective.Domain.Analysis;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.ViewModels.Remote;
using LogDetective.Infrastructure.Tests.Remote;
using NSubstitute;

namespace LogDetective.Desktop.Tests;

/// <summary>The way from "Add remote files" to records on the screen, against an SSH server inside the test process.</summary>
[Collection("ui")]
public class RemotePageTests(UiHost ui)
{
    private static string Lines(int from, int count) =>
        string.Concat(Enumerable.Range(from, count).Select(i => $"2026-12-29 10:{i / 60 % 60:00}:{i % 60:00}.000 [INFO] payments - remote message {i}\n"));

    private static TestSftpServer Server()
    {
        var server = new TestSftpServer();
        server.Files.Write("/var/log/app/app.log", Lines(0, 500));
        server.Files.Write("/var/log/app/app.log.1", Lines(0, 50));
        server.Files.Write("/var/log/app/worker.log", Lines(500, 20));
        server.Files.Write("/var/log/app/notes.md", "not a log");
        server.Files.Write("/var/log/nginx/access.log", Lines(0, 5));
        server.Files.Write("/home/reader/readme.txt", "hello");
        return server;
    }

    private static async Task UntilAsync(Func<bool> condition, string expectation, Func<string>? state = null)
    {
        for (var i = 0; i < 300; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail($"Did not happen: {expectation}. {state?.Invoke()}");
    }

    /// <summary>Lets the test act in the place of the user while the dialog is open.</summary>
    private RemoteWizardViewModel NewWizard(Domain.Sources.LogSource? source = null) => new(
        ui.Get<RemoteConnections>(), ui.Get<IRemoteProfileStore>(), ui.Get<RemoteSessionPool>(), ui.Get<IRemotePreviewer>(), ui.Dialogs, TimeProvider.System, source);

    private static void Fill(RemoteWizardViewModel wizard, TestSftpServer server)
    {
        wizard.Form.Host = "127.0.0.1";
        wizard.Form.Port = server.Port.ToString();
        wizard.Form.UserName = TestSftpServer.User;
        wizard.Form.Name = "Test server";
        wizard.Form.InitialDirectory = "/var/log/app";
    }

    private static async Task ConnectAsync(RemoteWizardViewModel wizard)
    {
        await wizard.NextCommand.ExecuteAsync(null);
        wizard.Form.Secret = TestSftpServer.Password;
        await wizard.NextCommand.ExecuteAsync(null);
        if (wizard.Host.NeedsDecision)
        {
            wizard.Host.IsCompared = true;
            await wizard.Host.TrustCommand.ExecuteAsync(null);
        }

        Assert.Equal(WizardStep.Files, wizard.Step);
    }

    private async Task RemoveProfilesAsync()
    {
        foreach (var profile in await ui.Get<RemoteConnections>().GetProfilesAsync(CancellationToken.None))
        {
            await ui.Get<RemoteConnections>().DeleteAsync(profile, CancellationToken.None);
        }
    }

    [Fact]
    public Task The_wizard_leads_from_a_host_name_to_records() => ui.RunAsync(async () =>
    {
        using var server = Server();
        var page = ui.Get<SourceManagerViewModel>();
        ui.Main.GoSourcesCommand.Execute(null);

        // The dialog is modal for the user. Here the wizard is worked through before it reports that it was closed.
        RemoteWizardViewModel wizard;
        await using (wizard = NewWizard())
        {
            var window = ui.OpenPage("Add remote files (SSH/SFTP)", wizard);
            await wizard.StartAsync();
            await wizard.NextCommand.ExecuteAsync(null);
            Assert.Equal(WizardStep.Connection, wizard.Step);
            Assert.Contains(wizard.Form.Errors, e => e.Contains("host name"));

            Fill(wizard, server);
            await ui.DrawAsync("remote-1-connection", window);
            await wizard.NextCommand.ExecuteAsync(null);
            Assert.Equal(WizardStep.Authentication, wizard.Step);
            await wizard.NextCommand.ExecuteAsync(null);
            Assert.Contains("Enter the password.", wizard.Form.Errors);
            await ui.DrawAsync("remote-2-authentication", window);

            // Testing does not accept an unknown server and does not send the password to it.
            wizard.Form.Secret = TestSftpServer.Password;
            await wizard.TestCommand.ExecuteAsync(null);
            Assert.Contains("have not confirmed its key", wizard.TestResult);
            Assert.Equal(0, server.Logins);

            await wizard.NextCommand.ExecuteAsync(null);
            Assert.Equal(WizardStep.Host, wizard.Step);
            Assert.True(wizard.Host.IsUnknown);
            Assert.StartsWith("SHA256:", wizard.Host.Review!.Offered.Fingerprint);
            Assert.False(wizard.Host.TrustCommand.CanExecute(null));
            Assert.False(wizard.NextCommand.CanExecute(null));
            Assert.Equal(0, server.Logins);
            await ui.DrawAsync("remote-3-host", window);

            wizard.Host.IsCompared = true;
            await wizard.Host.TrustCommand.ExecuteAsync(null);
            Assert.Equal(WizardStep.Files, wizard.Step);
            var explorer = wizard.Explorer;
            Assert.Equal("/var/log/app", explorer.Directory);
            Assert.Equal(["app.log", "app.log.1", "notes.md", "worker.log"], explorer.Entries.Select(e => e.Name));
            Assert.False(wizard.NextCommand.CanExecute(null));
            explorer.Entries[0].IsChosen = true;
            await ui.DrawAsync("remote-4-files", window);
            explorer.Selected = explorer.Entries[0];
            await UntilAsync(() => explorer.Preview?.Text is not null, $"a preview of {explorer.Selected?.Name}", () => $"{explorer.Selected?.Name}, loading {explorer.IsPreviewLoading}, {explorer.Preview?.Note}");
            Assert.Contains("remote message 499", explorer.Preview!.Text);
            await UntilAsync(() => explorer.Tree[0].IsLoaded, "the tree");
            await ui.DrawAsync("remote-4-files", window);

            await wizard.NextCommand.ExecuteAsync(null);
            Assert.Equal(WizardStep.Reading, wizard.Step);
            wizard.Reading.LastLines = 100;
            Assert.StartsWith("1 file, ", wizard.Reading.Estimate);
            await ui.DrawAsync("remote-5-reading", window);
            await wizard.NextCommand.ExecuteAsync(null);
            Assert.True(window.IsCompleted);
        }

        var (name, configuration) = wizard.Result!.Value;
        Assert.Equal("app.log (127.0.0.1)", name);
        Assert.DoesNotContain(TestSftpServer.Password, string.Join(' ', configuration.Settings.Values));

        // The same result through the page itself.
        var before = ui.Main.Session.Sources.Count;
        ui.Dialogs.ShowPage(Arg.Any<string>(), Arg.Any<IDialogPage>()).Returns(call =>
        {
            typeof(RemoteWizardViewModel).GetProperty(nameof(RemoteWizardViewModel.Result))!.SetValue(call.Arg<IDialogPage>(), wizard.Result);
            return true;
        });
        await page.AddRemoteCommand.ExecuteAsync(null);
        Assert.Equal(before + 1, ui.Main.Session.Sources.Count);
        Assert.True(page.IsRemoteSource);
        var source = page.Selected!;
        try
        {
            await UntilAsync(() => page.Fields.Single(f => f.Key == SftpSourceSettings.Connection).Options.Count > 0, "the name of the connection");
            foreach (var other in ui.Main.Session.Sources)
            {
                other.IsSelected = other.Id == source.Id;
            }

            ui.Main.GoExplorerCommand.Execute(null);
            await ui.Main.Explorer.SearchCommand.ExecuteAsync(null);
            Assert.Equal(100, ui.Main.Explorer.Entries.Count);
            var row = Assert.Single(ui.Main.Explorer.SourceStatuses);
            Assert.Equal("Read in part", row.State);
            Assert.Contains("only the last 100 lines", ui.Get<ResultsStore>().AccuracyReason);
            Assert.Equal(ResultAccuracy.Partial, ui.Get<ResultsStore>().Accuracy);
            await ui.DrawAsync("remote-results");

            ui.Main.GoSourcesCommand.Execute(null);
            await UntilAsync(() => page.RemoteActivity.HasActivity, "the activity");
            Assert.Contains(page.RemoteActivity.Rows, r => r is { Name: "Remote file", Value: "/var/log/app/app.log" });
            await ui.DrawAsync("remote-source");

            ui.Main.GoSettingsCommand.Execute(null);
            var settings = ui.Get<SettingsViewModel>();
            TrustedHostItem? Host() => settings.Remote.Hosts.FirstOrDefault(h => h.Record.Port == server.Port);
            await UntilAsync(() => Host() is not null, "the trusted server");
            Assert.Contains("SHA256:", Host()!.Details);
            await ui.DrawAsync("remote-settings");
            ui.Dialogs.Confirm("Forget server", Arg.Any<string>()).Returns(true);
            await settings.Remote.ForgetCommand.ExecuteAsync(Host());
            Assert.Null(Host());
        }
        finally
        {
            await ui.Main.Session.RemoveSourceAsync(source.Source);
            await RemoveProfilesAsync();
            foreach (var other in ui.Main.Session.Sources)
            {
                other.IsSelected = true;
            }
        }

        Assert.Empty(server.Forbidden);
    });

    [Fact]
    public Task Live_view_shows_new_lines_pauses_and_marks_gaps() => ui.RunAsync(async () =>
    {
        using var server = Server();
        await using var wizard = NewWizard();
        await wizard.StartAsync();
        Fill(wizard, server);
        await ConnectAsync(wizard);
        wizard.Explorer.Entries[0].IsChosen = true;
        await wizard.NextCommand.ExecuteAsync(null);
        wizard.Reading.PollMilliseconds = 100;
        wizard.Reading.IdlePollMilliseconds = 200;
        await wizard.NextCommand.ExecuteAsync(null);
        var source = new Domain.Sources.LogSource
        {
            Id = Domain.Sources.LogSource.NewId(), Name = "Remote", ProviderId = SftpSourceSettings.ProviderId, Type = Domain.Sources.LogSourceType.Sftp,
            Configuration = wizard.Result!.Value.Configuration,
        };
        await ui.Main.Session.AddSourceAsync(source);
        foreach (var other in ui.Main.Session.Sources)
        {
            other.IsSelected = other.Id == source.Id;
        }

        ui.Main.GoExplorerCommand.Execute(null);
        var explorer = ui.Main.Explorer;
        var tail = explorer.StartTailCommand.ExecuteAsync(null);
        try
        {
            await UntilAsync(() => explorer.Entries.Count == 200, "the first lines");
            await UntilAsync(() => explorer.SourceStatuses[0].State == "Live", "the live state");
            server.Files.Append("/var/log/app/app.log", Lines(500, 1));
            await UntilAsync(() => explorer.Entries.Any(e => e.Body.Contains("remote message 500")), "a new line");

            explorer.PauseTailCommand.Execute(null);
            await UntilAsync(() => explorer.SourceStatuses[0].State == "Paused", "the paused state");
            server.Files.Append("/var/log/app/app.log", Lines(501, 1));
            await Task.Delay(600);
            Assert.DoesNotContain(explorer.Entries, e => e.Body.Contains("remote message 501"));
            explorer.ResumeTailCommand.Execute(null);
            await UntilAsync(() => explorer.Entries.Any(e => e.Body.Contains("remote message 501")), "the line written during the pause");

            // The file is emptied and written again: what was lost in between cannot be known.
            Assert.Empty(explorer.ContinuityMarks);
            ((VirtualFiles.FileNode)server.Files.Get("/var/log/app/app.log")!).Truncate();
            server.Files.Append("/var/log/app/app.log", Lines(600, 3));
            await UntilAsync(() => explorer.Entries.Any(e => e.Body.Contains("remote message 602")), "lines after the file was emptied");
            Assert.Contains("may be missing", Assert.Single(explorer.ContinuityMarks).Message);
            Assert.Contains("may be missing or repeated", ui.Get<ResultsStore>().AccuracyReason);
            await ui.DrawAsync("remote-live");
        }
        finally
        {
            explorer.StopTailCommand.Execute(null);
            await tail;
            await ui.Main.Session.RemoveSourceAsync(source);
            await RemoveProfilesAsync();
            foreach (var other in ui.Main.Session.Sources)
            {
                other.IsSelected = true;
            }
        }
    });

    [Fact]
    public Task A_changed_key_stops_the_connection_until_it_is_reviewed() => ui.RunAsync(async () =>
    {
        using var server = Server();
        await using var wizard = NewWizard();
        var window = ui.OpenPage("Add remote files (SSH/SFTP)", wizard);
        await wizard.StartAsync();
        Fill(wizard, server);
        await ConnectAsync(wizard);
        var logins = server.Logins;
        var trusted = wizard.Host.State;
        Assert.Equal(RemoteState.Connected, trusted);

        server.RestartWithNewKey();
        wizard.BackCommand.Execute(null);
        Assert.Equal(WizardStep.Authentication, wizard.Step);
        Assert.True(wizard.Form.HasKnownSecret);
        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal(WizardStep.Host, wizard.Step);
        Assert.True(wizard.Host.IsChanged);
        Assert.NotEqual(wizard.Host.Review!.Previous!.Key.Fingerprint, wizard.Host.Review.Offered.Fingerprint);
        Assert.Equal(logins, server.Logins);
        await ui.DrawAsync("remote-3-changed", window);
        window.Close();
        Assert.False(window.IsCompleted);
        await RemoveProfilesAsync();
    });

    [Fact]
    public Task The_explorer_moves_filters_and_remembers() => ui.RunAsync(async () =>
    {
        using var server = Server();
        server.Files.Set("/var/log/secret", new VirtualFiles.DirectoryNode { IsDenied = true });
        await using var wizard = NewWizard();
        await wizard.StartAsync();
        Fill(wizard, server);
        await ConnectAsync(wizard);
        var explorer = wizard.Explorer;

        explorer.OnlyLogs = true;
        Assert.DoesNotContain(explorer.Entries, e => e.Name == "notes.md");
        explorer.Filter = "*.log";
        Assert.Equal(["app.log", "worker.log"], explorer.Entries.Select(e => e.Name));
        explorer.Filter = null;
        explorer.OnlyLogs = false;

        // What was chosen stays chosen while the user looks around.
        explorer.ToggleChosenCommand.Execute(explorer.Entries.Take(2).ToList());
        await explorer.UpCommand.ExecuteAsync(null);
        Assert.Equal("/var/log", explorer.Directory);
        Assert.Equal(2, explorer.Chosen.Count);
        await explorer.OpenEntryCommand.ExecuteAsync(explorer.Entries.Single(e => e.Name == "nginx"));
        Assert.Equal("/var/log/nginx", explorer.Directory);
        await explorer.BackCommand.ExecuteAsync(null);
        await explorer.BackCommand.ExecuteAsync(null);
        Assert.Equal("/var/log/app", explorer.Directory);
        Assert.True(explorer.Entries[0].IsChosen);
        Assert.False(explorer.BackCommand.CanExecute(null));
        await explorer.ForwardCommand.ExecuteAsync(null);
        Assert.Equal("/var/log", explorer.Directory);

        // A directory that may not be read is explained, and the list stays where it was.
        await explorer.GoCommand.ExecuteAsync("secret");
        Assert.Contains("/var/log/secret", explorer.Error);
        Assert.Equal("/var/log", explorer.Directory);
        await explorer.GoCommand.ExecuteAsync("/does/not/exist");
        Assert.NotNull(explorer.Error);

        await explorer.ToggleFavouriteCommand.ExecuteAsync(null);
        Assert.True(explorer.IsFavourite);
        Assert.Equal(["/var/log"], explorer.Favourites);
        Assert.Contains("/var/log/nginx", explorer.Recent);
        await RemoveProfilesAsync();
    });

    [Fact]
    public Task The_wizard_fits_a_small_window_and_the_light_theme() => ui.RunAsync(async () =>
    {
        using var server = Server();
        await using var wizard = NewWizard();
        var window = ui.OpenPage("Add remote files (SSH/SFTP)", wizard);
        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        await wizard.StartAsync();
        Fill(wizard, server);
        await ui.Main.ToggleThemeCommand.ExecuteAsync(null);
        try
        {
            await ui.DrawAsync("remote-light-1", window);
            await ConnectAsync(wizard);
            wizard.Explorer.ChooseDirectoryCommand.Execute(null);
            await wizard.Explorer.ToggleFavouriteCommand.ExecuteAsync(null);
            await ui.DrawAsync("remote-light-4", window);
            wizard.Explorer.Selected = wizard.Explorer.Entries[0];
            await UntilAsync(() => wizard.Explorer.Preview?.Text is not null, "a preview", () => $"{wizard.Explorer.Selected?.Name}, loading {wizard.Explorer.IsPreviewLoading}, {wizard.Explorer.Preview?.Note}");
            await ui.DrawAsync("remote-light-4", window);
            server.Files.Write("/var/log/app/old.log.gz", new byte[2_000_000]);
            await wizard.NextCommand.ExecuteAsync(null);
            Assert.True(wizard.Reading.HasDirectories);
            Assert.StartsWith("4 files, ", wizard.Reading.Estimate);
            Assert.Contains("must be transferred completely", wizard.Reading.TransferNotice);
            await ui.DrawAsync("remote-light-5", window);
        }
        finally
        {
            await ui.Main.ToggleThemeCommand.ExecuteAsync(null);
            window.Close();
            await RemoveProfilesAsync();
        }
    });

    [Fact]
    public Task Saved_connections_can_be_duplicated_and_removed() => ui.RunAsync(async () =>
    {
        using var server = Server();
        await using var wizard = NewWizard();
        await RemoveProfilesAsync();
        await wizard.StartAsync();
        Fill(wizard, server);
        await ConnectAsync(wizard);

        await using var second = NewWizard();
        await second.StartAsync();
        second.Selected = Assert.Single(second.Connections);
        Assert.True(second.Form.HasKnownSecret);
        Assert.Null(second.Form.Secret);
        await second.DuplicateCommand.ExecuteAsync(null);
        Assert.Equal("Test server (copy)", second.Selected!.Name);
        Assert.False(second.Form.HasKnownSecret);
        ui.Dialogs.Confirm("Remove connection", Arg.Any<string>()).Returns(true);
        await second.RemoveCommand.ExecuteAsync(null);
        Assert.Equal("Test server", Assert.Single(second.Connections).Name);
        await RemoveProfilesAsync();
    });
}
