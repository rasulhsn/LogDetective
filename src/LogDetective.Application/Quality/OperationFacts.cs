using LogDetective.Application.Clocks;
using LogDetective.Application.Definitions;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Application.Quality.Collectors;
using LogDetective.Application.Quality.Records;
using LogDetective.Application.Relationships;
using LogDetective.Application.Sequences;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Sequences;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Quality;

/// <summary>The records of one request, message or job.</summary>
/// <param name="IsCutAtStart">It begins where the logs of a service begin, so its real beginning may be missing for that reason.</param>
/// <param name="IsCutAtEnd">It ends where the logs of a service end.</param>
public sealed record ObservedOperation(Transaction Transaction, IReadOnlyList<QualityRecord> Records, bool IsCutAtStart, bool IsCutAtEnd)
{
    public IReadOnlyList<string> Services => Transaction.Services;
}

public sealed record PatternResult(SequencePattern Pattern, IReadOnlyList<SequenceMatch> Matches, string? Problem);

/// <summary>Results of the engines that need several records at once. Each one is calculated when the first rule asks for it.</summary>
public sealed class OperationFacts
{
    private readonly Lazy<IReadOnlyList<ObservedOperation>> _operations;
    private readonly Lazy<ClockAnalysis> _clocks;
    private readonly Lazy<IReadOnlyList<PatternResult>> _patterns;

    internal OperationFacts(string? problem, bool isSample, long records, Func<IReadOnlyList<ObservedOperation>> operations, Func<ClockAnalysis> clocks, Func<IReadOnlyList<PatternResult>> patterns)
    {
        Problem = problem;
        IsSample = isSample;
        Records = records;
        _operations = new(operations);
        _clocks = new(clocks);
        _patterns = new(patterns);
    }

    internal static OperationFacts None(string problem) => new(problem, false, 0, () => [], () => ClockAnalysis.Empty, () => []);

    /// <summary>Why there are no operations, or null.</summary>
    public string? Problem { get; }

    /// <summary>Only some operations were kept, each of them complete.</summary>
    public bool IsSample { get; }

    public long Records { get; }

    public IReadOnlyList<ObservedOperation> Operations => _operations.Value;

    public ClockAnalysis Clocks => _clocks.Value;

    /// <summary>The patterns of the workspace, applied to the same records.</summary>
    public IReadOnlyList<PatternResult> Patterns => _patterns.Value;
}

/// <summary>Applies the engines for transactions, clocks and patterns to the records that the sampler kept.</summary>
public sealed class OperationAnalyzer(RelationshipEngine relationships, ClockAnalyzer clocks, LdqlEngine ldql)
{
    private const int MaxMatches = 20_000;

    /// <summary>An operation closer than this to the end of the logs can be incomplete.</summary>
    private static readonly TimeSpan SmallestMargin = TimeSpan.FromSeconds(1);

    internal OperationFacts Analyze(OperationSampler sampler, IReadOnlyList<ObservedService> services, RecordReading reading, Workspace workspace, CancellationToken cancellationToken)
    {
        var entries = sampler.Entries;
        if (entries.Count == 0)
        {
            return OperationFacts.None("No record has an identifier of an operation, so no operation can be followed.");
        }

        return new OperationFacts(null, sampler.Divisor > 1, sampler.Records, Operations, Clocks, Patterns);

        IReadOnlyList<ObservedOperation> Operations()
        {
            var transactions = relationships.Analyze(entries, workspace.CorrelationRules, workspace.Relationships, reading.SourceNames, cancellationToken).Transactions;
            var durations = transactions.Select(t => t.ObservedDuration ?? TimeSpan.Zero).Order().ToList();
            var typical = durations.Count == 0 ? TimeSpan.Zero : durations[(int)(durations.Count * 0.95)];
            var margin = typical > SmallestMargin ? typical : SmallestMargin;
            var periods = services.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
            return transactions.Select(t =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var records = t.Confirmed.Select(m => new QualityRecord(m.Entry, reading)).ToList();
                var own = records.Select(r => periods.GetValueOrDefault(r.Service)).OfType<ObservedService>().Distinct().ToList();
                return new ObservedOperation(t, records, own.Exists(s => t.Start - margin <= s.First), own.Exists(s => t.End + margin >= s.Last));
            }).ToList();
        }

        ClockAnalysis Clocks() => clocks.Analyze(entries, workspace.CorrelationRules, workspace.Relationships, workspace.Clocks, reading.SourceNames, cancellationToken);

        IReadOnlyList<PatternResult> Patterns() => workspace.SequencePatterns.Select(p =>
        {
            try
            {
                var result = ldql.Evaluate(SequencePatterns.ToQuery(p), entries, workspace.Sources, new LdqlLimits { MaxRows = MaxMatches }, cancellationToken);
                return new PatternResult(p, result.Rows.Select(r => r.Detail).OfType<SequenceMatch>().ToList(), null);
            }
            catch (LdqlException ex)
            {
                return new PatternResult(p, [], ex.Diagnostics[0].Message);
            }
        }).ToList();
    }
}
