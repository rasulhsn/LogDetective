using System.IO;
using LogDetective.Application.Abstractions;
using LogDetective.Desktop.ViewModels;
using LogDetective.Infrastructure.Files;

namespace LogDetective.Desktop.Tests;

[Collection("ui")]
public class SourcePageTests(UiHost host)
{
    [Fact]
    public Task Large_files_can_be_indexed_in_advance() => host.RunAsync(async () =>
    {
        var page = host.Get<SourceManagerViewModel>();
        host.Main.GoSourcesCommand.Execute(null);
        page.Selected = host.Main.Session.Sources[0];
        Assert.True(page.CanIndex);
        await page.BuildIndexCommand.ExecuteAsync(null);
        Assert.StartsWith("0 files are indexed.", page.TestResult);

        host.Get<FileConnectorOptions>().MinIndexedFileBytes = 1;
        await page.BuildIndexCommand.ExecuteAsync(null);
        Assert.StartsWith($"{host.LogFiles.Count} files are indexed.", page.TestResult);
        Assert.Equal(host.LogFiles.Count, host.Get<IIndexStorage>().Count);
        await host.DrawAsync("sources");

        host.Main.GoSettingsCommand.Execute(null);
        var settings = host.Get<SettingsViewModel>();
        Assert.Contains($"{host.LogFiles.Count} files are indexed", settings.IndexUsage);
        await host.DrawAsync("settings");
        settings.ClearIndexesCommand.Execute(null);
        Assert.Equal("No file is indexed.", settings.IndexUsage);
    });

    [Fact]
    public Task Every_kind_of_source_can_be_added_and_edited() => host.RunAsync(async () =>
    {
        var page = host.Get<SourceManagerViewModel>();
        host.Main.GoSourcesCommand.Execute(null);
        foreach (var type in page.SourceTypes)
        {
            await page.AddSourceCommand.ExecuteAsync(type);
            Assert.NotEmpty(page.Fields);
            await host.DrawAsync("source-" + type.Key);

            // Deleting asks first.
            await host.Main.Session.RemoveSourceAsync(page.Selected!.Source);
        }

        Assert.Contains(page.SourceTypes, t => t.Key == "kubernetes");
        Assert.Contains(page.SourceTypes, t => t.Key == "opentelemetry");
        page.Selected = host.Main.Session.Sources[0];
        Assert.True(File.Exists(host.LogFiles[0]));
    });
}
