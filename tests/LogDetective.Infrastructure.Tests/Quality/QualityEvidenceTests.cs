using LogDetective.Application.Quality;
using LogDetective.Domain.Logs;

namespace LogDetective.Infrastructure.Tests.Quality;

/// <summary>From a finding back to the original records.</summary>
public sealed class QualityEvidenceTests : IDisposable
{
    private readonly QualityLab _lab = new();

    public void Dispose() => _lab.Dispose();

    private static string Failing(int i) => i % 50 == 7
        ? QualityLab.Json(i, "Order failed", "Error", ("exception", "System.InvalidOperationException"))
        : QualityLab.Json(i, $"Order {i} saved");

    [Fact]
    public async Task Records_are_read_again_from_their_source_and_taken_from_memory_when_they_are_there()
    {
        var source = _lab.Source("app", QualityLab.Lines(400, Failing));
        var analysis = await _lab.AnalyzeAsync(null, source);
        var evidence = analysis.Findings.First(f => f.Evidence.Count >= 3).Evidence.Take(3).ToList();
        var reader = _lab.Get<QualityEvidenceReader>();

        var read = await reader.ReadAsync(evidence, [], [source], default);
        Assert.Equal((0, 0), (read.Missing, read.Problems.Count));
        Assert.Equal(evidence.Select(e => e.RecordId), read.Entries.Select(e => e.RecordId));
        Assert.All(read.Entries.Zip(evidence), p => Assert.Equal(p.Second.Time, p.First.Timestamp));

        // The one in memory is the same object, so what the user already sees is not read twice.
        var known = read.Entries[1];
        var again = await reader.ReadAsync([evidence[1]], [known], [], default);
        Assert.Same(known, Assert.Single(again.Entries));
    }

    [Fact]
    public async Task Records_without_a_time_are_found_and_missing_ones_are_explained()
    {
        var source = _lab.Source("app", QualityLab.Lines(200, i => i % 20 == 3 ? QualityLab.Json(i, "No time", "Information", ("timestamp", QualityLab.Drop)) : QualityLab.Json(i, $"Order {i} saved")));
        var analysis = await _lab.AnalyzeAsync(null, source);
        var undated = analysis.Findings.SelectMany(f => f.Evidence).First(e => e.Time is null);
        var reader = _lab.Get<QualityEvidenceReader>();
        Assert.Equal("No time", Assert.Single((await reader.ReadAsync([undated], [], [source], default)).Entries).Body);

        var gone = await reader.ReadAsync([undated with { RecordId = "app.log:999999" }], [], [source], default);
        Assert.Equal((0, 1), (gone.Entries.Count, gone.Missing));
        Assert.Contains("no longer there", Assert.Single(gone.Problems));
        var removed = await reader.ReadAsync([undated], [], [], default);
        Assert.Contains("no longer part of the workspace", Assert.Single(removed.Problems));

        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync([undated], Array.Empty<LogEntry>(), [source], stopped.Token));
    }
}
