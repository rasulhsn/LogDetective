using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using LogDetective.Benchmarks;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.ViewModels.Investigation;
using LogDetective.Desktop.ViewModels.Quality;

namespace LogDetective.Desktop.Tests;

/// <summary>
/// Measures how long a key press would wait while 200,000 records are loaded and analysed. A measurement, not a check of a
/// function, so it runs only when LOGDETECTIVE_BENCHMARK names the file for the result.
/// </summary>
[Collection("ui")]
public class ResponsivenessTests(UiHost ui)
{
    private static readonly string? Output = Environment.GetEnvironmentVariable("LOGDETECTIVE_BENCHMARK");

    private sealed class BenchmarkFactAttribute : FactAttribute
    {
        public BenchmarkFactAttribute() => Skip = string.IsNullOrEmpty(Output) ? "LOGDETECTIVE_BENCHMARK is not set." : null;
    }

    [BenchmarkFact]
    public async Task Input_is_handled_while_the_application_works()
    {
        var path = Path.Combine(ui.WorkingDirectory, "large.jsonl");
        await Dataset.WriteAsync(path, json: true, 52L * 1024 * 1024);
        var lines = new List<string> { "| Action on 200,000 records | Duration | 95 % of inputs wait at most | Longest wait |", "|---|---:|---:|---:|" };
        await ui.RunAsync(async () =>
        {
            var session = ui.Get<WorkspaceSession>();
            foreach (var old in session.Sources.ToList())
            {
                await session.RemoveSourceAsync(old.Source);
            }

            await session.AddFilesAsync([path], includeRotated: false);
            ui.Main.GoExplorerCommand.Execute(null);

            var dispatcher = Dispatcher.CurrentDispatcher;
            async Task Measure(string name, Func<Task> action)
            {
                using var stop = new CancellationTokenSource();
                var waits = Task.Run(() => SampleAsync(dispatcher, stop.Token));
                var watch = Stopwatch.StartNew();
                await action();
                await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var duration = watch.Elapsed;
                await stop.CancelAsync();
                var sorted = (await waits).Order().ToList();
                lines.Add(FormattableString.Invariant($"| {name} | {duration.TotalSeconds:N1} s | {sorted[(int)(sorted.Count * 0.95)]:N0} ms | {sorted[^1]:N0} ms |"));
            }

            await Measure("Search in the explorer", () => ui.Main.Explorer.SearchCommand.ExecuteAsync(null));
            Assert.True(ui.Get<ResultsStore>().Entries.Count >= 199_000);
            await Measure("Investigate: waterfall and map", async () =>
            {
                ui.Main.GoInvestigationCommand.Execute(null);
                await (ui.Get<InvestigationViewModel>().AnalyzeCommand.ExecutionTask ?? Task.CompletedTask);
            });
            await Measure("Findings: all checks", async () =>
            {
                ui.Main.GoFindingsCommand.Execute(null);
                await (ui.Get<FindingsViewModel>().AnalyzeCommand.ExecutionTask ?? Task.CompletedTask);
            });
            var quality = ui.Get<LogQualityViewModel>();
            ui.Main.GoQualityCommand.Execute(null);
            quality.Scope.Select(QualityScopeKind.SelectedSources);
            await Measure("Log quality: full analysis with results while it runs", () => quality.AnalyzeCommand.ExecuteAsync(null));
            Assert.True(quality.Store.Analysis is { IsComplete: true, Records: >= 199_000 });
            await Measure("Log quality: every section once", async () =>
            {
                foreach (var section in quality.Sections)
                {
                    quality.Current = section;
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
            });
        });
        await File.WriteAllLinesAsync(Output!, lines);
    }

    /// <summary>Sends an empty input message every 10 ms and returns how long each one waited.</summary>
    private static async Task<List<double>> SampleAsync(Dispatcher dispatcher, CancellationToken stop)
    {
        var waits = new List<double>();
        while (!stop.IsCancellationRequested)
        {
            var watch = Stopwatch.StartNew();
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Input);
            waits.Add(watch.Elapsed.TotalMilliseconds);
            await Task.Delay(10, CancellationToken.None);
        }

        return waits;
    }
}
