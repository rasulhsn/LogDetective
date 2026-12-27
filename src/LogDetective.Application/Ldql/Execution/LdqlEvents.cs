using LogDetective.Application.Ldql.Semantics;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;

namespace LogDetective.Application.Ldql.Execution;

/// <summary>Result of checking a query without running it.</summary>
public sealed record LdqlAnalysis(
    LdqlQuery Query, IReadOnlyList<LdqlDiagnostic> Diagnostics, LdqlPlan? Plan)
{
    public bool IsValid => Plan is not null;
}

/// <summary>How a query will run: what each source does and which steps run on this machine.</summary>
public sealed record LdqlPlan(
    IReadOnlyList<LdqlSourcePlan> Sources, IReadOnlyList<PipelineStage> Stages, IReadOnlyList<LdqlColumn> Columns);

public sealed record LdqlSourcePlan(LogSource Source, QueryPlan Plan);

public abstract record LdqlEvent;

public sealed record LdqlStarted(LdqlPlan Plan) : LdqlEvent;

/// <summary>Rows of the result. Sensitive values are already masked when masking is on.</summary>
public sealed record LdqlRows(IReadOnlyList<LdqlRow> Rows) : LdqlEvent;

public sealed record LdqlProgress(long RecordsRead, TimeSpan Elapsed) : LdqlEvent;

public sealed record LdqlCompleted(LdqlReport Report) : LdqlEvent;

/// <summary>What can be relied on in a result.</summary>
public sealed record LdqlReport
{
    public required int Rows { get; init; }

    /// <summary>Records received from the sources after pre-filtering.</summary>
    public required long RecordsRead { get; init; }

    public required TimeSpan Duration { get; init; }

    /// <summary>Reasons why rows can be missing or values wrong. Empty when every source answered completely.</summary>
    public required IReadOnlyList<string> IncompleteReasons { get; init; }

    /// <summary>Facts worth knowing that do not make the result incomplete.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    public bool IsComplete => IncompleteReasons.Count == 0;
}

/// <summary>Everything a query over records in memory returned.</summary>
public sealed record LdqlResult(IReadOnlyList<LdqlColumn> Columns, IReadOnlyList<LdqlRow> Rows, LdqlReport Report);

/// <summary>The query has errors and was not run.</summary>
public sealed class LdqlException(IReadOnlyList<LdqlDiagnostic> diagnostics)
    : Exception(string.Join(Environment.NewLine, diagnostics.Where(d => d.Severity == LdqlSeverity.Error)))
{
    public IReadOnlyList<LdqlDiagnostic> Diagnostics { get; } = diagnostics;
}
