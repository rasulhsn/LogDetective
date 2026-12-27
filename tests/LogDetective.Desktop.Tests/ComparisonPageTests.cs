using LogDetective.Desktop.ViewModels;

namespace LogDetective.Desktop.Tests;

[Collection("ui")]
public class ComparisonPageTests(UiHost ui)
{
    [Fact]
    public Task The_result_belongs_to_the_sources_that_were_chosen_last() => ui.RunAsync(async () =>
    {
        var session = ui.Main.Session;
        var added = new List<Domain.Sources.LogSource>();
        foreach (var name in new[] { "payments", "shipping", "orders" })
        {
            added.Add(await session.AddFilesAsync([ui.LogFiles.Single(f => f.Contains(name, StringComparison.Ordinal))], includeRotated: false));
        }

        foreach (var source in session.Sources)
        {
            source.IsSelected = added.Any(a => a.Id == source.Id);
        }

        ui.Main.GoExplorerCommand.Execute(null);
        await ui.Main.Explorer.SearchCommand.ExecuteAsync(null);

        // The page starts to compare the first two sources; the choice changes before that has finished.
        ui.Main.GoComparisonCommand.Execute(null);
        var page = ui.Get<ComparisonViewModel>();
        page.SourceA = page.SourceOptions.Single(o => o.Key == added[0].Id);
        page.SourceB = page.SourceOptions.Single(o => o.Key == added[1].Id);
        for (var i = 0; i < 100 && page.IsComparing; i++)
        {
            await Task.Delay(20);
        }

        Assert.True(page.HasResult);
        Assert.Equal(("payments.jsonl", "shipping.jsonl"), (page.NameA, page.NameB));
        Assert.Single(page.OnlyInA);

        page.SourceB = page.SourceA;
        for (var i = 0; i < 100 && page.IsComparing; i++)
        {
            await Task.Delay(20);
        }

        Assert.False(page.HasResult);
        foreach (var source in added)
        {
            await session.RemoveSourceAsync(source);
        }

        foreach (var source in session.Sources)
        {
            source.IsSelected = true;
        }
    });
}
