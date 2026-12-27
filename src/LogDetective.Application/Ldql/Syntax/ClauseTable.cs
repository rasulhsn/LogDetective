namespace LogDetective.Application.Ldql.Syntax;

/// <param name="Parse">Called after the first keyword was read.</param>
public sealed record ClauseSyntax(IReadOnlyList<string> Keywords, string Description, string Template, Func<Parser, LdqlClause> Parse);

/// <summary>Clauses of the language, used by the parser, the editor's completion and the help panel.</summary>
public static class ClauseTable
{
    public static readonly IReadOnlyList<ClauseSyntax> All =
    [
        new(["LAST"], "Only records of the most recent period", "LAST 24h", p => new LastClause(p.ReadDuration())),
        new(["SINCE"], "Only records in a time range", "SINCE \"2026-12-01 08:00\" UNTIL \"2026-12-01 09:00\"", p => p.ReadSince()),
        new(["EXTRACT"], "Take a value out of a field", "EXTRACT order_id FROM message USING REGEX \"OrderId=(\\d+)\"", p => p.ReadExtract()),
        new(["LET"], "Define a calculated field", "LET seconds = number(elapsed) / 1000", p => new LetClause(p.ReadList(p.ReadAssignment))),
        new(["WHERE"], "Keep rows that satisfy a condition", "WHERE level >= \"Error\"", p => new WhereClause(p.ReadExpression())),
        new(["CORRELATE", "BY"], "One row per identifier value, across all sources", "CORRELATE BY correlation_id", p => p.ReadCorrelate()),
        new(["SEQUENCE", "BY"], "Find sequences of events", "SEQUENCE BY correlation_id WITHIN 30s \"Started\" THEN \"Completed\" FIND INCOMPLETE", p => p.ReadSequence()),
        new(["GROUP", "BY"], "One row per distinct value, with counts and other aggregates", "GROUP BY service, error_pattern", p => p.ReadGroup()),
        new(["SELECT"], "Choose the columns of the result", "SELECT timestamp, service, message", p => new SelectClause(p.ReadList(p.ReadNamedExpression))),
        new(["ORDER", "BY"], "Sort", "ORDER BY count DESC", p => new OrderClause(p.ReadList(p.ReadOrderItem))),
        new(["LIMIT"], "Return at most this many rows", "LIMIT 100", p => new LimitClause(p.ReadPositiveInteger())),
    ];
}
