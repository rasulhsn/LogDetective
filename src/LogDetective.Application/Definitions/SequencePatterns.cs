using LogDetective.Application.Ldql.Syntax;
using LogDetective.Domain.Sequences;

namespace LogDetective.Application.Definitions;

/// <summary>A pattern to start from. <see cref="Definition"/> is the text of a SEQUENCE clause.</summary>
public sealed record PatternTemplate(string Name, string Description, string Definition);

/// <summary>Turns saved patterns into queries and back.</summary>
public static class SequencePatterns
{
    public static IReadOnlyList<PatternTemplate> Templates { get; } =
    [
        new("Request and response", "Every request should be answered in time.",
            "SEQUENCE BY correlation_id WITHIN 30s \"request received\" AS Request THEN \"response sent\" AS Response FIND ANY"),
        new("Order process", "Several services complete one order. Payment and stock run at the same time.",
            "SEQUENCE BY correlation_id WITHIN 10m TOLERANCE 100ms \"order created\" AS Created THEN ALL OF (\"payment\" AS Payment, \"stock\" AS Stock) THEN \"shipped\" AS Shipped FIND ANY"),
        new("Success or explicit failure", "The operation must end in one of two known ways.",
            "SEQUENCE BY trace_id WITHIN 1m \"started\" AS Started THEN ANY OF (\"completed\" AS Completed, (level >= \"Error\") AS Failed) FIND ANY"),
        new("Message queue", "A published message is consumed once and never dead-lettered.",
            "SEQUENCE BY correlation_id WITHIN 5m OVERLAPPING \"published\" AS Published THEN \"consumed\" AS Consumed THEN NOT \"dead letter\" AS DeadLettered FIND ANY"),
        new("Repeated failures before success", "Finds operations that needed several attempts.",
            "SEQUENCE BY correlation_id WITHIN 5m (level >= \"Error\") AS Failure REPEAT 2 TO 20 THEN \"completed\" AS Success FIND COMPLETE"),
    ];

    /// <summary>The query that runs a pattern over every enabled source.</summary>
    public static string ToQuery(SequencePattern pattern) => ToQuery(pattern.Definition, pattern.Filter);

    public static string ToQuery(string definition, string? filter) =>
        "FROM all_sources\n" + (string.IsNullOrWhiteSpace(filter) ? string.Empty : $"WHERE {filter}\n") + definition;

    /// <summary>The clause of a definition, or null when the text is not a valid SEQUENCE clause.</summary>
    public static SequenceClause? Parse(string definition)
    {
        var parsed = Parser.Parse(ToQuery(definition, null));
        return parsed.HasErrors || parsed.Query.Clauses is not [SequenceClause clause] ? null : clause;
    }

    /// <summary>The canonical text of a clause, which makes versions comparable.</summary>
    public static string Print(SequenceClause clause) => Printer.Print(new LdqlQuery([], [clause])).Split('\n', 2)[1];
}
