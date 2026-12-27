using LogDetective.Application;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Queries;
using LogDetective.Application.Search;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.DependencyInjection;
using LogDetective.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace LogDetective.Integration.Tests;

/// <summary>Runs only when an environment variable says where the system is; otherwise it is reported as skipped, not as passed.</summary>
public sealed class SystemFactAttribute : FactAttribute
{
    public SystemFactAttribute(string variable)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
        {
            Skip = $"{variable} is not set. See tests/environments/README.md.";
        }
    }
}

/// <summary>
/// What every connector must do, checked against the real system: a search gives the same records as filtering all records
/// on this machine, with every kind of condition, with paging and through LDQL.
/// </summary>
public abstract class ConnectorContract : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "logdetective-integration-" + Guid.NewGuid().ToString("N"));
    private ServiceProvider _services = null!;
    private readonly List<string> _log = [];

    protected sealed record TestSystem(string ProviderId, LogSourceConfiguration Configuration, DateTimeOffset From, DateTimeOffset To, int? Expected);

    protected MemorySecrets Secrets { get; } = new();

    protected abstract Task<TestSystem> PrepareAsync();

    protected virtual Task CleanUpAsync() => Task.CompletedTask;

    public Task InitializeAsync()
    {
        var paths = new AppPaths(_directory);
        paths.EnsureCreated();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLogDetectiveApplication();
        services.AddLogDetectiveInfrastructure(paths);
        services.AddSingleton<ISecretStore>(Secrets);
        _services = services.BuildServiceProvider();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await CleanUpAsync();
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    protected async Task CheckAsync()
    {
        var system = await PrepareAsync();
        var connector = _services.GetRequiredService<ConnectorRegistry>().Get(system.ProviderId);
        Assert.Empty(connector.ValidateConfiguration(system.Configuration));
        var test = await connector.TestConnectionAsync(system.Configuration, default);
        Assert.True(test.Success, test.Message);

        var source = Source(system, system.Configuration);
        var window = new LogQuery { From = system.From, To = system.To, RequiresSubstringSearch = true };
        var all = await SearchAsync(source, window);
        Assert.True(all.Count > 0, "Nothing was found. " + string.Join(Environment.NewLine, _log));
        if (system.Expected is { } expected)
        {
            Assert.Equal(expected, all.Count);
        }

        Assert.Equal(all.Count, all.Select(e => e.RecordId).Distinct().Count());

        var failures = new List<string>();
        var queries = Queries(window, all).ToList();
        foreach (var (name, query) in queries)
        {
            var filter = LocalQueryFilter.Compile(query);
            Compare(name, all.Where(filter.Matches), await SearchAsync(source, query), failures);
        }

        // Small pages must not lose or repeat records with the same timestamp.
        Compare("small pages", all, await SearchAsync(Source(system, system.Configuration.With("pageSize", "7")), window with { PageSize = 7 }), failures);

        var from = system.From.UtcDateTime.ToString("O");
        var to = system.To.UtcDateTime.ToString("O");
        foreach (var ldql in new[] { "FROM all_sources WHERE level >= 'Warning'", "FROM all_sources GROUP BY service, level AGGREGATE count() AS n" })
        {
            var text = ldql.Replace("FROM all_sources", $"FROM all_sources WHERE timestamp >= '{from}' AND timestamp <= '{to}'").Replace("' WHERE", "' AND");
            var engine = _services.GetRequiredService<LdqlEngine>();
            var local = engine.Evaluate(text, all, [source], new LdqlLimits(), default);
            var remote = new List<LdqlRow>();
            await foreach (var item in engine.ExecuteAsync(text, [source], new LdqlLimits(), default))
            {
                remote.AddRange((item as LdqlRows)?.Rows ?? []);
            }

            if (!Rows(local.Rows).SequenceEqual(Rows(remote)))
            {
                failures.Add($"LDQL gives {remote.Count} rows instead of {local.Rows.Count}: {ldql}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        await CheckFailureIsIsolatedAsync(source, window, all.Count);
    }

    private static IEnumerable<string> Rows(IEnumerable<LdqlRow> rows) => rows.Select(r => r.Entry?.RecordId ?? string.Join('|', r.Values)).Order(StringComparer.Ordinal);

    /// <summary>A source that cannot be reached must be reported, and must not take the working one with it.</summary>
    private async Task CheckFailureIsIsolatedAsync(LogSource source, LogQuery query, int count)
    {
        var broken = source with { Id = "broken", ProviderId = "elasticsearch", Configuration = LogSourceConfiguration.From(("baseUrl", "http://127.0.0.1:9"), ("index", "logs"), ("timeoutSeconds", "5")) };
        var events = await _services.GetRequiredService<QueryOrchestrator>().ExecuteAsync([broken, source], query, default).ToListAsync();
        Assert.Equal("broken", Assert.Single(events.OfType<SourceFailed>()).SourceId);
        Assert.Equal(count, events.OfType<EntriesReceived>().Sum(e => e.Entries.Count));
        Assert.True(Assert.IsType<QueryCompleted>(events[^1]).IsPartial);
    }

    private static LogSource Source(TestSystem system, LogSourceConfiguration configuration) => new()
    {
        Id = "system", Name = "system", ProviderId = system.ProviderId, Type = LogSourceType.Plugin, Configuration = configuration, CreatedAt = DateTimeOffset.UtcNow, IsEnabled = true,
    };

    private async Task<List<LogEntry>> SearchAsync(LogSource source, LogQuery query)
    {
        var entries = new List<LogEntry>();
        await foreach (var item in _services.GetRequiredService<QueryOrchestrator>().ExecuteAsync([source], query, default))
        {
            Assert.True(item is not SourceFailed, (item as SourceFailed)?.Message);
            entries.AddRange((item as EntriesReceived)?.Entries ?? []);
            _log.Add(item.ToString());
        }

        return entries;
    }

    private static void Compare(string name, IEnumerable<LogEntry> expected, IReadOnlyCollection<LogEntry> actual, List<string> failures)
    {
        var missing = expected.ToDictionary(e => e.RecordId);
        var extra = actual.Where(e => !missing.Remove(e.RecordId)).ToList();
        if (missing.Count > 0 || extra.Count > 0)
        {
            failures.Add($"{name}: {missing.Count} missing ({missing.Values.FirstOrDefault()?.Body}), {extra.Count} unexpected ({extra.FirstOrDefault()?.Body})");
        }
    }

    /// <summary>Conditions made from the records that are there, so they apply to any system.</summary>
    private static IEnumerable<(string, LogQuery)> Queries(LogQuery window, List<LogEntry> all)
    {
        var middle = window.From!.Value + ((window.To!.Value - window.From.Value) / 2);
        yield return ("time", window with { From = middle });
        foreach (var level in all.Select(e => e.Severity).Distinct())
        {
            yield return ($"level {level}", window with { Severities = new HashSet<LogSeverity> { level } });
        }

        yield return ("two levels", window with { Severities = new HashSet<LogSeverity> { LogSeverity.Error, LogSeverity.Warning } });
        foreach (var text in new[] { "50% off_now [x]", "it's \"quoted\"", "C:\\temp\\a.txt", "sifariş", "ORDER 1", "der 12", "nothing has this", all[all.Count / 2].Body[..Math.Min(12, all[all.Count / 2].Body.Length)] }.Distinct())
        {
            yield return ($"text {text}", window with { SearchText = text });
            yield return ($"exact text {text}", window with { SearchText = text, CaseSensitive = true });
        }

        yield return ("regex", window with { SearchText = @"order \d*7\b", SearchMode = SearchMode.Regex });
        if (all.FirstOrDefault(e => e.TraceId is not null) is { } traced)
        {
            yield return ("trace", window with { CorrelationValue = traced.TraceId });
            yield return ("trace in capitals", window with { CorrelationValue = traced.TraceId!.ToUpperInvariant() });
            yield return ("trace filter", window with { Filters = [new LogFilter(WellKnownFields.TraceId, FilterOperator.Equals, traced.TraceId)] });
            yield return ("no trace", window with { Filters = [new LogFilter(WellKnownFields.TraceId, FilterOperator.NotExists, null)] });
            yield return ("other traces", window with { Filters = [new LogFilter(WellKnownFields.TraceId, FilterOperator.NotEquals, traced.TraceId)] });
        }

        if (all.FirstOrDefault(e => e.ServiceName is not null) is { } served)
        {
            yield return ("service", window with { Filters = [new LogFilter(WellKnownFields.ServiceName, FilterOperator.Equals, served.ServiceName)] });
            yield return ("service begins", window with { Filters = [new LogFilter(WellKnownFields.ServiceName, FilterOperator.StartsWith, served.ServiceName![..2])], SearchText = "order" });
        }
    }

    protected sealed class MemorySecrets : ISecretStore
    {
        private readonly Dictionary<string, string> _values = [];

        public Task<string> StoreAsync(string secret, string? existingReference, CancellationToken cancellationToken)
        {
            var reference = existingReference ?? Guid.NewGuid().ToString("N");
            _values[reference] = secret;
            return Task.FromResult(reference);
        }

        public Task<string?> GetAsync(string reference, CancellationToken cancellationToken) => Task.FromResult(_values.GetValueOrDefault(reference));

        public Task DeleteAsync(string reference, CancellationToken cancellationToken) => Task.FromResult(_values.Remove(reference));
    }
}

/// <summary>The same records for every system that the tests fill themselves.</summary>
internal sealed record SampleRecord(long Id, DateTimeOffset Time, string Level, string Service, string Message, string? TraceId)
{
    public const int Count = 1500;

    public static IReadOnlyList<SampleRecord> Create(DateTimeOffset start)
    {
        string[] levels = ["Debug", "Information", "Information", "Information", "Warning", "Error"];
        string[] services = ["orders", "payments", "Shipping API"];
        string[] special = ["50% off_now [x]", "it's \"quoted\"", "C:\\temp\\a.txt", "sifariş qəbul edildi", "Order 5 back\\slash", "50X offYnow x"];
        return Enumerable.Range(0, Count).Select(i => new SampleRecord(
            i,
            // Groups of ten share a timestamp.
            start.AddSeconds(i / 10 * 3),
            levels[i % levels.Length],
            services[i % services.Length],
            i % 25 == 0 ? $"{special[i / 25 % special.Length]} #{i}" : $"order {i} processed",
            i % 4 == 0 ? null : $"{i / 8:x32}")).ToList();
    }
}
