using System.Text;
using System.Text.Json;
using LogDetective.Application.Export;
using LogDetective.Application.Masking;
using LogDetective.Application.Quality;
using LogDetective.Application.Reporting;
using LogDetective.Application.Workspaces;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Workspaces;
using LogDetective.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogDetective.Infrastructure.Tests.Quality;

/// <summary>What leaves the analysis: saved results, reports and exports.</summary>
public sealed class QualityResultTests : IDisposable
{
    private const string Password = "Tr0ub4dor-Horse";
    private const string Card = "4111111111111111";
    private const string Mail = "jane.roe@customer-mail.net";
    private const string Token = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U";

    private readonly TempDir _dir = new();
    private readonly QualityLab _lab = new();
    private readonly SqliteDatabase _database;
    private readonly SqliteQualitySnapshotStore _store;

    public QualityResultTests()
    {
        _database = new SqliteDatabase(Path.Combine(_dir.Path, "test.db"), NullLogger<SqliteDatabase>.Instance);
        _store = new SqliteQualitySnapshotStore(_database);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _lab.Dispose();
        _dir.Dispose();
    }

    private Task<QualityAnalysis> LeakingAsync() => _lab.AnalyzeAsync(QualityLab.Lines(120, i => QualityLab.Json(i, (i % 4) switch
    {
        0 => $"Sign-in failed, password={Password}",
        1 => $"Card {Card} was charged",
        2 => $"Mail to {Mail} sent",
        _ => "Request done",
    }, i % 10 == 0 ? "Error" : "Information", ("authorization", "Bearer " + Token), ("tenant", "north"))));

    private static void HoldsNoSecret(string text)
    {
        foreach (var secret in new[] { Password, Card, Mail, Token, "4111" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private async Task<string> WorkspaceAsync(string name)
    {
        var workspace = Workspace.Create(name, QualityLab.T0);
        await new SqliteWorkspaceRepository(_database).SaveAsync(workspace, default);
        return workspace.Id;
    }

    [Fact]
    public async Task A_saved_result_is_complete_and_holds_no_text_of_a_record()
    {
        var analysis = await LeakingAsync();
        Assert.Contains(analysis.Findings, f => f.IsCritical && f.Evidence.Any(e => e.Text.Length > 0));
        var workspace = await WorkspaceAsync("w");
        var snapshot = QualitySnapshot.Create(" Before the fix ", analysis, QualityLab.T0);
        await _store.SaveAsync(workspace, snapshot, new SnapshotRetention(), default);

        var info = Assert.Single(await _store.ListAsync(workspace, default));
        Assert.Equal(("Before the fix", analysis.Score.Value, analysis.Score.Grade, 120L), (info.Name, info.Score, info.Grade, info.Records));
        var read = await _store.GetAsync(info.Id, default);
        Assert.Equal(JsonSerializer.Serialize(snapshot, WorkspaceSerializer.Options), JsonSerializer.Serialize(read, WorkspaceSerializer.Options));
        Assert.All(read!.Analysis.Rules.SelectMany(r => r.Evidence), e => Assert.True(e.Text.Length == 0 && e.RecordId.Length > 0));
        Assert.All(read.Analysis.Fields, f => Assert.Empty(f.Examples));
        HoldsNoSecret(JsonSerializer.Serialize(read, WorkspaceSerializer.Options));

        // The same logs, saved or not, are no change.
        var comparison = QualityComparer.Compare(read.Analysis, analysis);
        Assert.Equal(0, comparison.ScoreChange);
        Assert.All(comparison.Rules, r => Assert.Equal(RuleChangeKind.Unchanged, r.Kind));
        Assert.Empty(comparison.Warnings);
    }

    [Fact]
    public async Task Old_results_are_deleted_by_number_and_age()
    {
        var analysis = await _lab.AnalyzeAsync(QualityLab.Lines(30, i => QualityLab.Json(i, "Request done")));
        var (a, b) = (await WorkspaceAsync("a"), await WorkspaceAsync("b"));
        await _store.SaveAsync(b, QualitySnapshot.Create("other", analysis, QualityLab.T0), new SnapshotRetention(), default);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(i < 3 ? 0 : 1, await _store.SaveAsync(a, QualitySnapshot.Create($"s{i}", analysis, QualityLab.T0.AddDays(i)), new SnapshotRetention(3), default));
        }

        Assert.Equal(["s4", "s3", "s2"], (await _store.ListAsync(a, default)).Select(s => s.Name));
        Assert.Equal(1, await _store.DeleteExpiredAsync(a, new SnapshotRetention(50, 2), QualityLab.T0.AddDays(4.5), default));
        var left = await _store.ListAsync(a, default);
        Assert.Equal(["s4", "s3"], left.Select(s => s.Name));
        await _store.DeleteAsync([left[0].Id], default);
        Assert.Null(await _store.GetAsync(left[0].Id, default));

        // Deleting a workspace deletes its results and no others.
        await new SqliteWorkspaceRepository(_database).DeleteAsync(a, default);
        Assert.Empty(await _store.ListAsync(a, default));
        Assert.Single(await _store.ListAsync(b, default));
    }

    [Fact]
    public async Task A_damaged_or_newer_result_is_reported_and_kept()
    {
        var workspace = await WorkspaceAsync("w");
        var snapshot = QualitySnapshot.Create("s", await _lab.AnalyzeAsync(QualityLab.Lines(30, i => QualityLab.Json(i, "Request done"))), QualityLab.T0);
        await _store.SaveAsync(workspace, snapshot, new SnapshotRetention(), default);
        async Task<string> ErrorAfterAsync(string sql)
        {
            await using (var connection = await _database.OpenAsync(default))
            {
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                await command.ExecuteNonQueryAsync();
            }

            return (await Assert.ThrowsAsync<InvalidDataException>(() => _store.GetAsync(snapshot.Id, default))).Message;
        }

        Assert.Contains("cannot be read", await ErrorAfterAsync("UPDATE quality_snapshots SET document = x'0102';"));
        Assert.Contains("newer version", await ErrorAfterAsync("UPDATE quality_snapshots SET format = 99;"));
        Assert.Single(await _store.ListAsync(workspace, default));
    }

    [Fact]
    public async Task Reports_contain_everything_that_is_needed_and_no_secret()
    {
        var analysis = await LeakingAsync();
        var (cost, _) = LoggingCostEstimator.Estimate(analysis with { Volume = analysis.Volume with { Last = analysis.Volume.First!.Value.AddDays(1) } }, new LoggingCost { IngestPerGigabyte = 1 }, []);
        var report = QualityReportBuilder.Build(new QualityReportContent
        {
            Title = "Quality of orders", WorkspaceName = "Shop", Summary = $"Checked with password={Password}", Analysis = analysis, Rules = _lab.Analyzer.Infos, Cost = cost,
            Comparison = QualityComparer.Compare(analysis, analysis with { IsComplete = false }), SourceName = _ => "orders log",
        }, new SensitiveDataMasker(), QualityLab.T0);
        var headings = report.Blocks.OfType<HeadingBlock>().Where(h => h.Level == 1).Select(h => h.Text).ToList();
        Assert.Equal(["Summary", "Overall assessment", "Scope and limits", "Score by category", "Improvements with the largest effect", "Findings", "Comparison of the services", "Volume", "Comparison", "Checks without a result", "Method"], headings);
        using var stream = new MemoryStream();
        await HtmlReportWriter.WriteAsync(report, stream, default);
        var html = Encoding.UTF8.GetString(stream.ToArray());
        HoldsNoSecret(html);
        foreach (var text in new[] { "General Purpose (version", "of 100 points, grade C", "version 1.0 of the analysis", "SEC-001", "orders log", "What to do:", "How it is checked again:", "no proof of compliance", "Estimated cost", "second result is not complete" })
        {
            Assert.Contains(text, html, StringComparison.Ordinal);
        }

        Assert.All(analysis.Findings, f => Assert.Contains(f.RuleId + ":", html, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Json_and_csv_hold_all_findings_and_no_secret()
    {
        var analysis = await LeakingAsync();
        using var stream = new MemoryStream();
        await QualityExport.WriteJsonAsync(analysis, _lab.Analyzer.Infos, QualityLab.T0, stream, default);
        var json = Encoding.UTF8.GetString(stream.ToArray());
        HoldsNoSecret(json);
        using var document = JsonDocument.Parse(json);
        Assert.Equal((1, 120), (document.RootElement.GetProperty("formatVersion").GetInt32(), document.RootElement.GetProperty("analysis").GetProperty("records").GetInt32()));
        Assert.Equal(analysis.Findings.Count(), document.RootElement.GetProperty("advice").GetArrayLength());

        stream.SetLength(0);
        var formula = analysis.Findings.First() with { Observation = "=1+1" };
        await QualityExport.WriteCsvAsync(analysis, analysis.Findings.Skip(1).Prepend(formula), _lab.Analyzer.Infos, _ => "orders log", stream, default);
        var csv = Encoding.UTF8.GetString(stream.ToArray());
        HoldsNoSecret(csv);
        Assert.Equal(analysis.Findings.Count() + 1, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("\"'=1+1\"", csv);
        Assert.Contains("orders: ", csv);
    }

    [Fact]
    public async Task A_database_of_an_older_version_gets_the_new_table()
    {
        var path = Path.Combine(_dir.Path, "old.db");
        await new SqliteDatabase(path, NullLogger<SqliteDatabase>.Instance).EnsureInitializedAsync(default);
        await using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE quality_snapshots; DELETE FROM schema_version WHERE version = 3;";
            await command.ExecuteNonQueryAsync();
        }

        Assert.Empty(await new SqliteQualitySnapshotStore(new SqliteDatabase(path, NullLogger<SqliteDatabase>.Instance)).ListAsync("w", default));
    }
}
