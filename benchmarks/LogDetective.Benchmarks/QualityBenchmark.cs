using System.Diagnostics;
using LogDetective.Application.Quality;
using LogDetective.Application.Queries;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.DependencyInjection;

namespace LogDetective.Benchmarks;

/// <summary>Measures the log quality analysis on one large file: speed, memory, the first result and the reaction to Stop.</summary>
internal static class QualityBenchmark
{
    private sealed class Watcher(Action<QualityProgress> action) : IProgress<QualityProgress>
    {
        public void Report(QualityProgress value) => action(value);
    }

    public static async Task RunAsync(IServiceProvider provider, string directory, IEnumerable<int> megabytes)
    {
        var analyzer = provider.GetRequiredService<LogQualityAnalyzer>();
        var small = Path.Combine(directory, "warm-up.jsonl");
        await Dataset.WriteAsync(small, json: true, 4L * 1024 * 1024);
        await analyzer.AnalyzeAsync(Request(small, QualityMode.Full), null, default); // compiles the code paths; not measured

        Console.WriteLine($"{Environment.ProcessorCount} logical processors, .NET {Environment.Version}\n");
        Console.WriteLine("| File | Records | Way of reading | Time | Throughput | First result | Largest working set | Stopped after |");
        Console.WriteLine("|---|---:|---|---:|---:|---:|---:|---:|");
        foreach (var size in megabytes)
        {
            var path = Path.Combine(directory, $"shop-{size}.jsonl");
            var records = await Dataset.WriteAsync(path, json: true, size * 1024L * 1024);
            await MeasureAsync("only reading, first time", async _ =>
            {
                var query = new LogQuery { MaxResults = int.MaxValue };
                await foreach (var item in provider.GetRequiredService<QueryOrchestrator>().ExecuteAsync([Source(path)], query, default))
                {
                    if (item is SourceFailed failed)
                    {
                        throw new InvalidOperationException(failed.Message);
                    }
                }

                return records;
            });
            foreach (var mode in new[] { QualityMode.Full, QualityMode.Sample, QualityMode.Quick })
            {
                await MeasureAsync(mode switch { QualityMode.Full => "full analysis", QualityMode.Sample => "sample of 10 %", _ => "quick scan, 20,000 records" }, async progress =>
                {
                    var result = await analyzer.AnalyzeAsync(Request(path, mode), progress, default);
                    return result.Scope.RecordsRead;
                });
            }

            Console.WriteLine($"| {size:N0} MB | | Stop during the full analysis | | | | | {await StopAsync(path):N0} ms |");
            File.Delete(path);

            async Task MeasureAsync(string name, Func<IProgress<QualityProgress>, Task<long>> action)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                using var stop = new CancellationTokenSource();
                using var process = Process.GetCurrentProcess();
                long largest = 0;
                var sampler = Task.Run(async () =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        process.Refresh();
                        largest = Math.Max(largest, process.WorkingSet64);
                        await Task.Delay(100);
                    }
                });
                var watch = Stopwatch.StartNew();
                TimeSpan? first = null;
                var read = await action(new Watcher(p => first ??= p.Preview is null ? null : watch.Elapsed));
                var time = watch.Elapsed;
                await stop.CancelAsync();
                await sampler;
                var speed = (double)size * read / records / time.TotalSeconds;
                Console.WriteLine($"| {size:N0} MB | {read:N0} | {name} | {time.TotalSeconds:N1} s | {speed:N1} MB/s | {(first is { } f ? $"{f.TotalSeconds:N1} s" : "with the end")} | {largest / 1048576.0:N0} MB | |");
            }
        }

        async Task<double> StopAsync(string path)
        {
            using var stop = new CancellationTokenSource();
            var analysis = analyzer.AnalyzeAsync(Request(path, QualityMode.Full), new Watcher(_ => { }), stop.Token);
            await Task.Delay(3000);
            var watch = Stopwatch.StartNew();
            await stop.CancelAsync();
            var partial = await analysis;
            return partial.IsComplete ? throw new InvalidOperationException("The file is too small to stop the analysis.") : watch.Elapsed.TotalMilliseconds;
        }
    }

    private static LogSource Source(string path) => new()
    {
        Id = Path.GetFileName(path), Name = Path.GetFileName(path), ProviderId = FileSourceSettings.ProviderId, Type = LogSourceType.File, Configuration = LogSourceConfiguration.From((FileSourceSettings.Paths, path)),
        CreatedAt = DateTimeOffset.UtcNow, IsEnabled = true,
    };

    private static QualityRequest Request(string path, QualityMode mode) => new()
    {
        Workspace = Workspace.Create("benchmark", DateTimeOffset.UtcNow) with { Sources = [Source(path)] }, Profile = QualityProfiles.General, Description = "benchmark", Sources = [Source(path)], Query = new LogQuery(),
        Mode = mode, SampleShare = 0.1, QuickRecords = 20_000,
    };
}
