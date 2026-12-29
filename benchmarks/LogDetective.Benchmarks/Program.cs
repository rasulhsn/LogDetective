using System.Diagnostics;
using System.Globalization;
using LogDetective.Application;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Detection;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Queries;
using LogDetective.Application.Relationships;
using LogDetective.Application.Sources;
using LogDetective.Benchmarks;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;
using LogDetective.Infrastructure.DependencyInjection;
using LogDetective.Infrastructure.Files;
using LogDetective.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

// Usage: dotnet run -c Release --project benchmarks/LogDetective.Benchmarks [size of each file in MB, default 200]
//        dotnet run -c Release --project benchmarks/LogDetective.Benchmarks -- quality [size in MB ..., default 100]
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var isQuality = args is ["quality", ..];
var megabytes = args.Length > 0 && !isQuality ? int.Parse(args[0]) : 200;
var directory = Directory.CreateTempSubdirectory("logdetective-benchmark").FullName;
try
{
    var paths = new AppPaths(Path.Combine(directory, "data"));
    paths.EnsureCreated();
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddLogDetectiveApplication();
    services.AddLogDetectiveInfrastructure(paths);
    await using var provider = services.BuildServiceProvider();
    if (isQuality)
    {
        await QualityBenchmark.RunAsync(provider, directory, args.Length > 1 ? args[1..].Select(int.Parse) : [100]);
        return;
    }

    var options = provider.GetRequiredService<FileConnectorOptions>();
    var indexes = provider.GetRequiredService<IIndexStorage>();
    var orchestrator = provider.GetRequiredService<QueryOrchestrator>();
    var ldql = provider.GetRequiredService<LdqlEngine>();

    Console.WriteLine($"{Environment.ProcessorCount} logical processors, .NET {Environment.Version}, {megabytes} MB per file\n");
    Console.WriteLine("| Measurement | Time | Result | Peak managed memory |");
    Console.WriteLine("|---|---:|---|---:|");
    foreach (var json in new[] { true, false })
    {
        var name = json ? "JSON" : "Text";
        var path = Path.Combine(directory, json ? "shop.jsonl" : "shop.log");
        var records = await Dataset.WriteAsync(path, json, megabytes * 1024L * 1024);
        var source = new LogSource { Id = name, Name = name, ProviderId = FileSourceSettings.ProviderId, Type = LogSourceType.File, Configuration = LogSourceConfiguration.From((FileSourceSettings.Paths, path)), CreatedAt = DateTimeOffset.UtcNow, IsEnabled = true };
        var orders = records / 8;
        var middle = Dataset.Start.AddMilliseconds(orders / 2 * 40);
        (string, LogQuery)[] searches =
        [
            ("one minute", new LogQuery { From = middle, To = middle.AddMinutes(1) }),
            ("one trace", new LogQuery { CorrelationValue = Dataset.TraceId(orders / 3) }),
            ("rare text", new LogQuery { SearchText = $"received order {orders / 4} of" }),
            ("errors", new LogQuery { Severities = new HashSet<LogSeverity> { LogSeverity.Error } }),
        ];

        async Task<string> SearchAsync(LogQuery query)
        {
            long found = 0, scanned = 0;
            await foreach (var item in orchestrator.ExecuteAsync([source], query with { MaxResults = int.MaxValue }, default))
            {
                found += (item as EntriesReceived)?.Entries.Count ?? 0;
                scanned += (item as SourceCompleted)?.ScannedCount ?? 0;
            }

            return $"{found:N0} found, {scanned:N0} of {records:N0} records read";
        }

        options.MaxIndexBytes = 0;
        await SearchAsync(searches[0].Item2); // compiles the code paths; not measured
        await MeasureAsync($"{name}: read everything, no index", async () => await SearchAsync(new LogQuery()));
        foreach (var (title, query) in searches.Take(json ? 4 : 1))
        {
            await MeasureAsync($"{name}: {title}, no index", () => SearchAsync(query));
        }

        options.MaxIndexBytes = long.MaxValue;
        var indexer = (ISourceIndexer)provider.GetRequiredService<ConnectorRegistry>().Get(FileSourceSettings.ProviderId);
        await MeasureAsync($"{name}: make the index", async () =>
        {
            await indexer.BuildIndexAsync(source.Configuration, new Progress<IndexProgress>(), default);
            return $"{indexes.SizeOnDisk / 1048576.0:N1} MB ({100.0 * indexes.SizeOnDisk / new FileInfo(path).Length:N1} % of the file)";
        });
        foreach (var (title, query) in searches)
        {
            await MeasureAsync($"{name}: {title}, indexed", () => SearchAsync(query));
        }

        await File.AppendAllLinesAsync(path, File.ReadLines(path).Take(50_000).ToList());
        await MeasureAsync($"{name}: extend the index by 50,000 lines", async () =>
        {
            await indexer.BuildIndexAsync(source.Configuration, new Progress<IndexProgress>(), default);
            return string.Empty;
        });

        if (json)
        {
            await MeasureAsync("LDQL: group all records", async () =>
            {
                long rows = 0;
                await foreach (var item in ldql.ExecuteAsync("GROUP BY service, level AGGREGATE count() AS n, avg(amount) AS average", [source], new LdqlLimits(), default))
                {
                    rows += (item as LdqlRows)?.Rows.Count ?? 0;
                }

                return $"{rows} groups";
            });

            var entries = new List<LogEntry>();
            await foreach (var item in orchestrator.ExecuteAsync([source], new LogQuery { MaxResults = 200_000 }, default))
            {
                entries.AddRange((item as EntriesReceived)?.Entries ?? []);
            }

            var workspace = Workspace.Create("benchmark", DateTimeOffset.UtcNow) with { Sources = [source] };
            await MeasureAsync($"Relationships of {entries.Count:N0} records", () => Task.Run(() =>
            {
                var result = provider.GetRequiredService<RelationshipEngine>().Analyze(entries, workspace.CorrelationRules, workspace.Relationships, new Dictionary<string, string>(), default);
                return $"{result.Transactions.Count:N0} transactions";
            }));
            await MeasureAsync($"All checks on {entries.Count:N0} records", async () =>
            {
                var report = await provider.GetRequiredService<DetectionEngine>().RunAsync(entries, workspace, default);
                return $"{report.Findings.Count} findings, {report.Templates.Count} message patterns";
            });
        }

        indexes.Clear();
    }
}
finally
{
    SqliteConnection.ClearAllPools();
    Directory.Delete(directory, recursive: true);
}

static async Task MeasureAsync(string name, Func<Task<string>> action)
{
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    long peak = 0;
    using var stop = new CancellationTokenSource();
    var sampler = Task.Run(async () =>
    {
        while (!stop.IsCancellationRequested)
        {
            peak = Math.Max(peak, GC.GetTotalMemory(false));
            await Task.Delay(10);
        }
    });
    var watch = Stopwatch.StartNew();
    var result = await action();
    var time = watch.Elapsed;
    await stop.CancelAsync();
    await sampler;
    Console.WriteLine($"| {name} | {(time.TotalSeconds >= 1 ? $"{time.TotalSeconds:N2} s" : $"{time.TotalMilliseconds:N0} ms")} | {result} | {peak / 1048576.0:N0} MB |");
}
