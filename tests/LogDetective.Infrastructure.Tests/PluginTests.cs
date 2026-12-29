using System.Reflection;
using LogDetective.Application;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Detection;
using LogDetective.Application.Plugins;
using LogDetective.Application.Quality;
using LogDetective.Application.Sources;
using LogDetective.Domain.Detection;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;
using LogDetective.Infrastructure.DependencyInjection;
using LogDetective.Infrastructure.Files;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Plugins;
using LogDetective.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogDetective.Infrastructure.Tests;

public sealed class PluginTests : IDisposable
{
    private const string Sample = "Sample.Plugin";

    private static readonly string SampleFile = typeof(PluginTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "SamplePlugin").Value!;

    private readonly TempDir _dir = new();
    private readonly AppPaths _paths;

    public PluginTests() => _paths = new AppPaths(_dir.Path);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _dir.Dispose();
    }

    private string Install(string id, byte[] assembly)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_paths.PluginsDirectory, id)).FullName;
        File.WriteAllBytes(Path.Combine(folder, id + ".dll"), assembly);
        return folder;
    }

    private PluginCatalog Start() => PluginCatalog.Load(_paths.PluginsDirectory, _paths.PluginApprovalsPath, NullLogger.Instance);

    private PluginInfo Allowed(string id)
    {
        Start().Approve(id);
        return Start().Plugins.Single(p => p.Id == id);
    }

    [Fact]
    public void No_code_runs_before_the_user_allows_it()
    {
        Assert.Empty(Start().Plugins);
        Install(Sample, File.ReadAllBytes(SampleFile));
        var catalog = Start();
        Assert.Equal(PluginStatus.NeedsApproval, catalog.Plugins.Single().Status);
        Assert.Empty(catalog.Connectors);
        catalog.Approve(Sample);
        Assert.Equal(PluginStatus.ApprovedForNextStart, catalog.Plugins.Single().Status);

        catalog = Start();
        Assert.Equal((PluginStatus.Loaded, "Sample plugin"), (catalog.Plugins.Single().Status, catalog.Plugins.Single().Name));
        Assert.Equal(4, catalog.Plugins.Single().Contributions.Count);
        catalog.Revoke(Sample);
        Assert.Equal(PluginStatus.NeedsApproval, Start().Plugins.Single().Status);
    }

    [Fact]
    public void Changed_or_added_files_need_a_new_permission()
    {
        var folder = Install(Sample, File.ReadAllBytes(SampleFile));
        Assert.Equal(PluginStatus.Loaded, Allowed(Sample).Status);
        File.WriteAllText(Path.Combine(folder, "extra.dll"), "x");
        var catalog = Start();
        Assert.Equal(PluginStatus.Changed, catalog.Plugins.Single().Status);
        Assert.Empty(catalog.Detectors);
        Assert.Equal(PluginStatus.Loaded, Allowed(Sample).Status);
    }

    [Fact]
    public void A_damaged_list_of_permissions_allows_nothing()
    {
        Install(Sample, File.ReadAllBytes(SampleFile));
        Allowed(Sample);
        File.WriteAllText(_paths.PluginApprovalsPath, "{ damaged");
        Assert.Equal(PluginStatus.NeedsApproval, Start().Plugins.Single().Status);
    }

    [Fact]
    public void Faulty_plugins_do_not_affect_the_others()
    {
        Install(Sample, File.ReadAllBytes(SampleFile));
        Install("Bad.Image", [1, 2, 3]);
        Install("Bad.NoEntry", File.ReadAllBytes(typeof(NSubstitute.Substitute).Assembly.Location));
        Install("Bad.OtherIds", File.ReadAllBytes(SampleFile));
        Install("nodot", File.ReadAllBytes(SampleFile));
        Directory.CreateDirectory(Path.Combine(_paths.PluginsDirectory, "Bad.Empty"));
        var first = Start();
        foreach (var plugin in first.Plugins.ToList())
        {
            first.Approve(plugin.Id);
        }

        var catalog = Start();
        var problems = catalog.Plugins.ToDictionary(p => p.Id, p => p.Problem);
        Assert.Equal([Sample], catalog.Plugins.Where(p => p.Status == PluginStatus.Loaded).Select(p => p.Id));
        Assert.NotNull(problems["Bad.Image"]);
        Assert.Contains("exactly one public class", problems["Bad.NoEntry"]);
        Assert.Contains("must begin with 'Bad.OtherIds.'", problems["Bad.OtherIds"]);
        Assert.Contains("contain a dot", problems["nodot"]);
        Assert.Contains("does not contain 'Bad.Empty.dll'", problems["Bad.Empty"]);
        Assert.Single(catalog.Connectors);
    }

    [Fact]
    public async Task Features_work_like_built_in_ones()
    {
        Install(Sample, File.ReadAllBytes(SampleFile));
        Allowed(Sample);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLogDetectiveApplication();
        services.AddLogDetectiveInfrastructure(_paths);
        services.AddLogDetectivePlugins(_paths, NullLogger.Instance);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });

        Assert.True(provider.GetRequiredService<ConnectorRegistry>().TryGet("sample.plugin.processes", out var processes));
        var own = Environment.ProcessId.ToString();
        Assert.Contains(await processes.QueryAsync("p", LogSourceConfiguration.From(), new LogQuery(), default).ToListAsync(), e => e.RecordId.StartsWith(own + ":", StringComparison.Ordinal));

        const string parser = "Sample.Plugin.logfmt";
        Assert.True(provider.GetRequiredService<ParserFactory>().IsKnown(parser));
        var log = _dir.File("app.log", """
            ts=2026-01-01T10:00:00Z level=info service=orders msg="heartbeat \"ok\"" n=1
            ts=2026-01-01T10:00:30Z level=info service=orders msg=heartbeat
            ts=2026-01-01T10:05:00Z level=error service=orders msg=heartbeat
            nothing to read here
            """);
        var files = provider.GetRequiredService<FileLogConnector>();
        var configuration = LogSourceConfiguration.From((FileSourceSettings.Paths, log), (FileSourceSettings.Parser, parser));
        var entries = await files.QueryAsync("f", configuration, new LogQuery(), default).ToListAsync();
        Assert.Equal(4, entries.Count);
        Assert.Equal(("heartbeat \"ok\"", "orders", LogSeverity.Information, (object?)"1"), (entries[0].Body, entries[0].ServiceName, entries[0].Severity, entries[0].Attributes["n"]));
        Assert.True(entries[3].IsMalformed);

        var report = await provider.GetRequiredService<DetectionEngine>().RunAsync(entries, Workspace.Create("w", DateTimeOffset.UtcNow), default);
        var finding = Assert.Single(report.Findings, f => f.DetectorId == "Sample.Plugin.heartbeat");
        Assert.Equal((FindingBasis.Observed, 2L), (finding.Basis, finding.EvidenceCount));

        // A rule of a plugin takes part in the analysis without a change there, and a profile can switch it off.
        const string rule = "Sample.Plugin.sql-text";
        var queries = _dir.File("sql.log", string.Join('\n', Enumerable.Range(0, 40).Select(i => $"ts=2026-01-01T10:00:{i:00}Z level=info service=orders msg=\"SELECT {i} FROM t\"")));
        var source = new LogSource { Id = "q", Name = "q", Type = LogSourceType.File, ProviderId = files.ProviderId, Configuration = LogSourceConfiguration.From((FileSourceSettings.Paths, queries), (FileSourceSettings.Parser, parser)) };
        async Task<RuleOutcome> JudgeAsync(QualityProfile profile) =>
            (await provider.GetRequiredService<LogQualityAnalyzer>().AnalyzeAsync(new QualityRequest { Workspace = Workspace.Create("w", DateTimeOffset.UtcNow), Profile = profile, Description = "q", Sources = [source] }, null, default))
            .Rules.Single(r => r.RuleId == rule);
        var outcome = await JudgeAsync(QualityProfiles.General);
        Assert.Equal((RuleStatus.Finding, 40L, (double?)0), (outcome.Status, outcome.Affected, outcome.Score));
        Assert.Equal(RuleStatus.Disabled, (await JudgeAsync(QualityProfiles.General.WithRule(new QualityRuleSettings { RuleId = rule, IsEnabled = false }))).Status);
    }

    [Fact]
    public void Plugins_can_be_switched_off()
    {
        Install(Sample, File.ReadAllBytes(SampleFile));
        Allowed(Sample);
        var services = new ServiceCollection().AddLogDetectivePlugins(_paths, NullLogger.Instance, enabled: false);
        Assert.Empty(services.BuildServiceProvider().GetRequiredService<IPluginCatalog>().Plugins);
    }
}
