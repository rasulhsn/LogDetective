using System.IO;
using System.Reflection;
using LogDetective.Application.Plugins;
using LogDetective.Desktop.ViewModels;
using LogDetective.Infrastructure.Plugins;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LogDetective.Desktop.Tests;

[Collection("ui")]
public class PluginPageTests(UiHost host)
{
    [Fact]
    public Task A_plugin_is_allowed_only_after_confirmation() => host.RunAsync(async () =>
    {
        var directory = Path.Combine(host.WorkingDirectory, "plugin-page");
        var sample = typeof(PluginPageTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "SamplePlugin").Value!;
        File.Copy(sample, Path.Combine(Directory.CreateDirectory(Path.Combine(directory, "Sample.Plugin")).FullName, "Sample.Plugin.dll"));
        PluginCatalog Start() => PluginCatalog.Load(directory, Path.Combine(directory, "allowed.json"), NullLogger.Instance);

        var page = new PluginsViewModel(Start(), host.Dialogs);
        page.Load();
        var item = Assert.Single(page.Items);
        Assert.Equal((true, false), (item.CanAllow, item.CanBlock));

        host.Dialogs.Confirm("Allow plugin", Arg.Any<string>()).Returns(false);
        page.AllowCommand.Execute(item);
        Assert.Equal(PluginStatus.NeedsApproval, page.Items[0].Plugin.Status);

        host.Dialogs.Confirm("Allow plugin", Arg.Is<string>(t => t.Contains(item.Plugin.Fingerprint))).Returns(true);
        page.AllowCommand.Execute(item);
        Assert.Equal(PluginStatus.ApprovedForNextStart, page.Items[0].Plugin.Status);

        page = new PluginsViewModel(Start(), host.Dialogs);
        page.Load();
        Assert.Equal("Active", page.Items[0].Status);

        host.Main.GoSettingsCommand.Execute(null);
        var settings = host.Get<SettingsViewModel>();
        foreach (var shown in page.Items)
        {
            settings.Plugins.Items.Add(shown);
        }

        await host.DrawAsync("settings-plugins");
        host.FindIn<System.Windows.Controls.ScrollViewer>(host.Find<LogDetective.Desktop.Views.SettingsView>()).ScrollToVerticalOffset(900);
        await host.DrawAsync("settings-plugins");
        settings.Plugins.Load();
    });
}
