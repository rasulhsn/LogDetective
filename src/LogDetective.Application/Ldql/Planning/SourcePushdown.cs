using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Domain.Correlation;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;

namespace LogDetective.Application.Ldql.Planning;

/// <summary>
/// Derives the source query that reads fewer records. It is only a pre-filter: it may let too much through but never
/// drops a record the query would keep, because every condition is evaluated again locally. A condition that a source
/// could understand differently is therefore not sent.
/// </summary>
public static class SourcePushdown
{
    public static LogQuery Build(LdqlQuery query, BoundQuery bound, LdqlLimits limits)
    {
        var from = bound.From;
        var to = bound.To;
        HashSet<LogSeverity>? severities = null;
        string? text = null;
        string? identifier = null;

        foreach (var condition in RecordConditions(query))
        {
            switch (condition)
            {
                case BinaryExpression { Left: FieldExpression field, Right: LiteralExpression { Value: string value } } b when Known(field, bound) is { } name:
                    if (name == "level")
                    {
                        Restrict(LevelsFor(b.Operator, value));
                    }
                    else if (name == "message" && b.Operator is ("CONTAINS" or "STARTS WITH" or "ENDS WITH") && IsPlainText(value) && value.Length > (text?.Length ?? 2))
                    {
                        text = value; // the longest text excludes the most records
                    }
                    else if (name is ("trace_id" or "correlation_id" or "span_id") && b.Operator is ("=" or "==") && IdentifierNormalizer.IsCaseless(value))
                    {
                        identifier ??= value;
                    }
                    else if (name == "timestamp" && Values.ParseTime(value) is { } time)
                    {
                        if (b.Operator is ">" or ">=")
                        {
                            from = from is null || time > from ? time : from;
                        }
                        else if (b.Operator is "<" or "<=")
                        {
                            to = to is null || time < to ? time : to;
                        }
                    }

                    break;
                case InExpression { Operand: FieldExpression field } i when Known(field, bound) == "level" && i.Items.All(x => x is LiteralExpression { Value: string }):
                    Restrict(i.Items.SelectMany(x => LevelsFor("=", (string)((LiteralExpression)x).Value!) ?? []));
                    break;
            }
        }

        return new LogQuery
        {
            From = from,
            To = to,
            Severities = severities ?? new HashSet<LogSeverity>(),
            SearchText = text,
            RequiresSubstringSearch = true,
            CorrelationValue = identifier,
            MaxResults = limits.MaxRecords,
            PageSize = 1000,
            Timeout = limits.Timeout,
        };

        void Restrict(IEnumerable<LogSeverity>? allowed)
        {
            if (allowed is not null)
            {
                severities = severities is null ? [.. allowed] : [.. severities.Intersect(allowed)];
            }
        }
    }

    /// <summary>Conditions that every result row depends on: those before rows are grouped, joined with AND.</summary>
    private static IEnumerable<LdqlExpression> RecordConditions(LdqlQuery query)
    {
        foreach (var clause in query.Clauses)
        {
            switch (clause)
            {
                case LastClause or SinceClause or ExtractClause or LetClause:
                    break;
                case WhereClause w:
                    foreach (var part in Split(w.Condition))
                    {
                        yield return part;
                    }

                    break;
                default:
                    yield break;
            }
        }
    }

    private static IEnumerable<LdqlExpression> Split(LdqlExpression e) =>
        e is BinaryExpression { Operator: "AND" } and ? Split(and.Left).Concat(Split(and.Right)) : [e];

    /// <summary>The standard field a name refers to, unless the query or the workspace gives the name another meaning.</summary>
    private static string? Known(FieldExpression field, BoundQuery bound) =>
        field.Path.IsSimple && !bound.Scope.IsCalculated(field.Name) ? FieldResolver.Find(field.Name)?.Name : null;

    private static IEnumerable<LogSeverity>? LevelsFor(string op, string text)
    {
        var level = SeverityMapper.FromText(text);
        var known = Enum.GetValues<LogSeverity>().Where(s => s != LogSeverity.Unknown);
        return op switch
        {
            _ when level == LogSeverity.Unknown => null,
            "=" or "==" => [level],
            ">=" => known.Where(s => s >= level),
            ">" => known.Where(s => s > level),
            "<=" => known.Where(s => s <= level),
            "<" => known.Where(s => s < level),
            _ => null,
        };
    }

    /// <summary>Text that is stored the same way in every format, so it has no escaped form that a source would miss.</summary>
    private static bool IsPlainText(string text) => text.All(c => c is >= ' ' and <= '~' and not ('"' or '\\' or '<' or '>' or '&' or '\''));
}
