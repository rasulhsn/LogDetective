using System.IO;
using System.Text;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.Views;
using NSubstitute;

namespace LogDetective.Desktop.Tests;

[Collection("ui")]
public class ReportPageTests(UiHost ui)
{
    [Fact]
    public Task Report_is_saved_in_both_formats() => ui.RunAsync(async () =>
    {
        ui.Main.GoExplorerCommand.Execute(null);
        await ui.Main.Explorer.SearchCommand.ExecuteAsync(null);
        ui.Main.GoReportCommand.Execute(null);
        var page = ui.Get<ReportViewModel>();
        page.Title = "Uğursuz ödənişlər – Платежи 支付 ✕";
        page.Summary = "Ödəniş xidməti bəzi sifarişlərdə vaxtında cavab vermir.\nNövbəti addım: şlüzün qeydlərini yoxlamaq.";
        page.IncludeRecords = true;
        page.MaxRecords = 120;

        var folder = Environment.GetEnvironmentVariable("LOGDETECTIVE_SHOTS") is { Length: > 0 } shots ? shots : ui.WorkingDirectory;
        foreach (var (extension, command) in new[] { (".html", page.SaveHtmlCommand), (".pdf", page.SavePdfCommand) })
        {
            var path = Path.Combine(folder, "report" + extension);
            ui.Dialogs.SaveFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Is<string>(n => n.EndsWith(extension))).Returns(path);
            await command.ExecuteAsync(null);
            Assert.True(page.StatusKind == StatusKind.Success, page.Status);
            Assert.True(new FileInfo(path).Length > 10_000);
        }

        await ui.DrawAsync("report");
        Assert.NotNull(ui.Find<ReportView>());
        Assert.Contains("(2)", page.FindingsText);
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(folder, "report.pdf"))[..4]));
    });
}
