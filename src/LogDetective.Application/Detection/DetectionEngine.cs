using System.Diagnostics;
using LogDetective.Application.Common;
using LogDetective.Application.Definitions;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Application.Relationships;
using LogDetective.Domain.Detection;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.Logging;

namespace LogDetective.Application.Detection;

/// <param name="Problem">Why a detector did not finish. The others are not affected.</param>
public sealed record DetectorRun(string DetectorId, string Name, int Findings, TimeSpan Duration, string? Problem);

public sealed record DetectionReport(IReadOnlyList<Finding> Findings, IReadOnlyList<DetectorRun> Runs, IReadOnlyList<LogTemplate> Templates, IReadOnlyList<string> Notes);

/// <summary>Runs every enabled detector and the user's LDQL rules over records in memory.</summary>
public sealed class DetectionEngine(IEnumerable<IDetector> detectors, RelationshipEngine relationships, RecordExpressions expressions, LdqlEngine ldql, ILogger<DetectionEngine> logger)
{
    private const int MaxFindings = 200;

    public IReadOnlyList<IDetector> Detectors { get; } = detectors.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public async Task<DetectionReport> RunAsync(IReadOnlyCollection<LogEntry> entries, Workspace workspace, CancellationToken cancellationToken)
    {
        var names = workspace.Sources.ToDictionary(s => s.Id, s => s.Name);
        var input = new DetectionInput(
            entries,
            () => relationships.Analyze(entries, workspace.CorrelationRules, workspace.Relationships, names, cancellationToken),
            expression => expressions.Compile(expression, names));
        var settings = workspace.Detectors.GroupBy(d => d.DetectorId).ToDictionary(g => g.Key, g => g.Last());
        var tasks = Detectors.Where(d => settings.GetValueOrDefault(d.Id)?.IsEnabled ?? true)
            .Select(d => (d.Id, d.Name, Run: new Func<IEnumerable<Finding>>(() => d.Detect(input, new DetectorValues(d, settings.GetValueOrDefault(d.Id)?.Values), cancellationToken))))
            .Concat(workspace.DetectionRules.Where(r => r.IsEnabled).Select(r => ("rule:" + r.Id, r.Name, new Func<IEnumerable<Finding>>(() => RunRule(r, entries, workspace, cancellationToken)))))
            .ToList();
        var results = new (DetectorRun Run, IReadOnlyList<Finding> Findings)[tasks.Count];
        await Parallel.ForAsync(0, tasks.Count, new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 8) }, (i, _) =>
        {
            var (id, name, run) = tasks[i];
            var watch = Stopwatch.StartNew();
            var found = new List<Finding>();
            string? problem = null;
            try
            {
                foreach (var finding in run())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (found.Count == MaxFindings)
                    {
                        problem = $"Only the first {MaxFindings} findings are shown. Raise the thresholds to see fewer and stronger ones.";
                        break;
                    }

                    found.Add(finding with { DetectorId = id, DetectorName = name });
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // One faulty detector or rule must not hide what the others found.
                logger.LogWarning(ex, "Detector {Detector} failed", id);
                problem = SensitiveDataDetector.Mask(ex is LdqlException l ? l.Diagnostics[0].Message : ex.Message);
            }

            results[i] = (new DetectorRun(id, name, found.Count, watch.Elapsed, problem), found);
            return ValueTask.CompletedTask;
        });

        var miner = new TemplateMiner();
        foreach (var entry in entries)
        {
            miner.Add(entry);
        }

        var notes = new List<string>();
        var undated = entries.Count - input.Dated.Count;
        if (undated > 0)
        {
            notes.Add($"{undated:N0} records have no timestamp and were left out of every check that needs time.");
        }

        if (miner.Unassigned > 0)
        {
            notes.Add($"{miner.Unassigned:N0} messages were not assigned to a pattern because there are too many patterns.");
        }

        return new DetectionReport(
            results.SelectMany(r => r.Findings).OrderByDescending(f => f.Severity).ThenBy(f => f.Start ?? DateTimeOffset.MaxValue).ToList(),
            results.Select(r => r.Run).ToList(), miner.Templates.OrderByDescending(t => t.Count).ToList(), notes);
    }

    private IEnumerable<Finding> RunRule(DetectionRule rule, IReadOnlyCollection<LogEntry> entries, Workspace workspace, CancellationToken cancellationToken)
    {
        var result = ldql.Evaluate(rule.Query, entries, workspace.Sources, new LdqlLimits { MaxRows = MaxFindings + 1 }, cancellationToken);
        foreach (var row in result.Rows)
        {
            var values = result.Columns.Zip(row.Values).Where(p => p.Second is not null).Select(p => $"{p.First.Name} = {Values.ToText(p.Second)}");
            var evidence = row.Entry is { } entry ? [entry] : row.Detail is Sequences.SequenceMatch match ? match.Steps.SelectMany(s => s.Events).Select(e => e.Entry).ToList() : new List<LogEntry>();
            var finding = new Finding(rule.Name, string.Join(", ", values), rule.Severity, FindingBasis.Observed);
            yield return evidence.Count == 0 ? finding : finding.WithEvidence(evidence) with { Service = evidence[0].ServiceName };
        }
    }
}
