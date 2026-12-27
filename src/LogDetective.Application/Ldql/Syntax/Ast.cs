using LogDetective.Application.Fields;

namespace LogDetective.Application.Ldql.Syntax;

/// <summary>Syntax tree of a query. The text editor and the visual builder both produce and consume this model.</summary>
public abstract record LdqlNode
{
    public TextSpan Span { get; init; }
}

public sealed record LdqlQuery(IReadOnlyList<SourceName> Sources, IReadOnlyList<LdqlClause> Clauses) : LdqlNode
{
    /// <summary>No names means every source.</summary>
    public bool IsAllSources => Sources.Count == 0;
}

public sealed record SourceName(string Name) : LdqlNode;

// ---- Clauses ---------------------------------------------------------------------------------------------------

public abstract record LdqlClause : LdqlNode;

public sealed record LastClause(TimeSpan Duration) : LdqlClause;

public sealed record SinceClause(string From, string? Until) : LdqlClause;

public enum ExtractMethod
{
    Regex = 0,
    JsonPath = 1,
}

public sealed record ExtractClause(string Name, FieldExpression Field, ExtractMethod Method, string Pattern) : LdqlClause
{
    public TextSpan PatternSpan { get; init; }
}

public sealed record LetClause(IReadOnlyList<NamedExpression> Items) : LdqlClause;

public sealed record WhereClause(LdqlExpression Condition) : LdqlClause;

public sealed record CorrelateClause(IReadOnlyList<FieldExpression> Fields, TimeSpan? Within) : LdqlClause;

public sealed record GroupClause(IReadOnlyList<NamedExpression> Keys, IReadOnlyList<NamedExpression> Aggregates) : LdqlClause;

public sealed record SelectClause(IReadOnlyList<NamedExpression> Items) : LdqlClause;

public sealed record OrderClause(IReadOnlyList<OrderItem> Items) : LdqlClause;

public sealed record LimitClause(int Count) : LdqlClause;

public sealed record OrderItem(LdqlExpression Expression, bool Descending) : LdqlNode;

/// <param name="Name">The alias, or null when the name follows from the expression.</param>
public sealed record NamedExpression(LdqlExpression Expression, string? Name) : LdqlNode;

// ---- Sequences -------------------------------------------------------------------------------------------------

public enum SequenceFind
{
    Any = 0,
    Complete,
    Incomplete,
    Timeout,
    Open,
    OutOfOrder,
    Duplicate,
    Violated,
}

public sealed record SequenceClause(IReadOnlyList<FieldExpression> By, IReadOnlyList<SequenceStep> Steps, SequenceFind Find) : LdqlClause
{
    /// <summary>Longest time from the first to the last event. Null means no limit.</summary>
    public TimeSpan? Within { get; init; }

    /// <summary>Clock differences up to this size are not reported as a wrong order.</summary>
    public TimeSpan Tolerance { get; init; }

    /// <summary>A repeated first event starts another sequence instead of being a duplicate.</summary>
    public bool Overlapping { get; init; }

    /// <summary>Records that match no step are reported as unexpected.</summary>
    public bool Strict { get; init; }
}

public abstract record SequenceStep : LdqlNode;

public enum StepPresence
{
    Required = 0,
    Optional = 1,
    Forbidden = 2,
}

public sealed record EventStep(LdqlExpression Condition) : SequenceStep
{
    public StepPresence Presence { get; init; }

    public string? Name { get; init; }

    public int MinCount { get; init; } = 1;

    public int MaxCount { get; init; } = 1;

    /// <summary>Longest time after the step before it.</summary>
    public TimeSpan? Within { get; init; }
}

/// <summary>Every branch must happen, in any order relative to the others.</summary>
public sealed record AllOfStep(IReadOnlyList<IReadOnlyList<SequenceStep>> Branches) : SequenceStep;

/// <summary>One of the branches must happen.</summary>
public sealed record AnyOfStep(IReadOnlyList<IReadOnlyList<SequenceStep>> Branches) : SequenceStep;

// ---- Expressions -----------------------------------------------------------------------------------------------

public abstract record LdqlExpression : LdqlNode;

/// <param name="Value">string, long, double, bool, <see cref="TimeSpan"/> or null.</param>
public sealed record LiteralExpression(object? Value) : LdqlExpression;

public sealed record FieldExpression(FieldPath Path) : LdqlExpression
{
    public string Name => Path.ToString();

    public bool Equals(FieldExpression? other) => other is not null && Name == other.Name;

    public override int GetHashCode() => Name.GetHashCode(StringComparison.Ordinal);
}

public sealed record CallExpression(string Function, IReadOnlyList<LdqlExpression> Arguments) : LdqlExpression;

public sealed record NotExpression(LdqlExpression Operand) : LdqlExpression;

public sealed record NegateExpression(LdqlExpression Operand) : LdqlExpression;

/// <param name="Operator">AND, OR, or a symbol from <see cref="OperatorTable"/>.</param>
public sealed record BinaryExpression(string Operator, LdqlExpression Left, LdqlExpression Right) : LdqlExpression;

public sealed record InExpression(LdqlExpression Operand, IReadOnlyList<LdqlExpression> Items) : LdqlExpression;

public sealed record BetweenExpression(LdqlExpression Operand, LdqlExpression Low, LdqlExpression High) : LdqlExpression;

public sealed record IsNullExpression(LdqlExpression Operand) : LdqlExpression;
