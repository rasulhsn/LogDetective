using System.Globalization;
using System.Text;
using LogDetective.Application.Fields;

namespace LogDetective.Application.Ldql.Syntax;

/// <summary>Writes a syntax tree as formatted text. Parsing the text gives the same tree again.</summary>
public static class Printer
{
    public static string Print(LdqlQuery query)
    {
        var builder = new StringBuilder("FROM ");
        builder.Append(query.IsAllSources ? "all_sources" : string.Join(", ", query.Sources.Select(s => Quote(s.Name))));
        foreach (var clause in query.Clauses)
        {
            builder.Append('\n').Append(Print(clause));
        }

        return builder.ToString();
    }

    public static string Print(LdqlClause clause) => clause switch
    {
        LastClause c => $"LAST {DurationText.Format(c.Duration)}",
        SinceClause c => $"SINCE {Quote(c.From)}" + (c.Until is null ? string.Empty : $" UNTIL {Quote(c.Until)}"),
        ExtractClause c => $"EXTRACT {Name(c.Name)} FROM {Print(c.Field)} USING {(c.Method == ExtractMethod.Regex ? "REGEX" : "JSONPATH")} {Quote(c.Pattern)}",
        LetClause c => "LET " + string.Join(", ", c.Items.Select(i => $"{Name(i.Name!)} = {Print(i.Expression)}")),
        WhereClause c => "WHERE " + PrintCondition(c.Condition),
        CorrelateClause c => $"CORRELATE BY {List(c.Fields)}" + Within(c.Within),
        GroupClause c => $"GROUP BY {List(c.Keys)}" + (c.Aggregates.Count == 0 ? string.Empty : $"\n  AGGREGATE {List(c.Aggregates)}"),
        SelectClause c => $"SELECT {List(c.Items)}",
        OrderClause c => "ORDER BY " + string.Join(", ", c.Items.Select(i => Print(i.Expression) + (i.Descending ? " DESC" : string.Empty))),
        LimitClause c => $"LIMIT {c.Count.ToString(CultureInfo.InvariantCulture)}",
        SequenceClause c => Print(c),
        _ => throw new NotSupportedException($"{clause.GetType().Name} cannot be printed."),
    };

    public static string Print(LdqlExpression expression) => Print(expression, 0);

    public static string Keyword(SequenceFind find) => find == SequenceFind.OutOfOrder ? "OUT_OF_ORDER" : find.ToString().ToUpperInvariant();

    /// <summary>A name as it must be written in a query: in backticks when it is not a plain word.</summary>
    public static string Name(string name) =>
        name.Length > 0 && (char.IsLetter(name[0]) || name[0] is '_' or '@') && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '@') &&
        !Parser.IsReserved(name) && name.ToUpperInvariant() is not ("TRUE" or "FALSE" or "NULL")
            ? name
            : $"`{name.Replace("`", string.Empty, StringComparison.Ordinal)}`";

    public static string Quote(string text)
    {
        var builder = new StringBuilder("\"");
        for (var i = 0; i < text.Length; i++)
        {
            builder.Append(text[i] switch
            {
                '"' => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                // A lone backslash can stay, which keeps regular expressions readable.
                '\\' when i + 1 == text.Length || text[i + 1] is '\\' or '"' or '\'' or 'n' or 'r' or 't' or '\n' or '\r' or '\t' => "\\\\",
                var c => c.ToString(),
            });
        }

        return builder.Append('"').ToString();
    }

    private static string Print(SequenceClause c)
    {
        var builder = new StringBuilder($"SEQUENCE BY {List(c.By)}{Within(c.Within)}");
        if (c.Tolerance > TimeSpan.Zero)
        {
            builder.Append($" TOLERANCE {DurationText.Format(c.Tolerance)}");
        }

        builder.Append(c.Overlapping ? " OVERLAPPING" : string.Empty).Append(c.Strict ? " STRICT" : string.Empty);
        builder.Append("\n  ").Append(string.Join("\n  THEN ", c.Steps.Select(Print)));
        return builder.Append("\n  FIND ").Append(Keyword(c.Find)).ToString();
    }

    private static string Print(SequenceStep step)
    {
        switch (step)
        {
            case AllOfStep s:
                return $"ALL OF ({Branches(s.Branches)})";
            case AnyOfStep s:
                return $"ANY OF ({Branches(s.Branches)})";
            case EventStep e:
                var builder = new StringBuilder(e.Presence switch
                {
                    StepPresence.Optional => "OPTIONAL ",
                    StepPresence.Forbidden => "NOT ",
                    _ => string.Empty,
                });
                builder.Append(e.Condition is BinaryExpression { Operator: "CONTAINS", Left: FieldExpression { Name: "message" }, Right: LiteralExpression { Value: string text } }
                    ? Quote(text)
                    : $"({Print(e.Condition)})");
                builder.Append(e.Name is null ? string.Empty : $" AS {Name(e.Name)}");
                if (e.MinCount != 1 || e.MaxCount != 1)
                {
                    builder.Append(CultureInfo.InvariantCulture, $" REPEAT {e.MinCount}").Append(e.MaxCount == e.MinCount ? string.Empty : $" TO {e.MaxCount}");
                }

                return builder.Append(Within(e.Within)).ToString();
            default:
                throw new NotSupportedException();
        }

        static string Branches(IEnumerable<IReadOnlyList<SequenceStep>> branches) =>
            string.Join(", ", branches.Select(b => string.Join(" THEN ", b.Select(Print))));
    }

    /// <summary>Breaks a long top-level AND chain over several lines.</summary>
    private static string PrintCondition(LdqlExpression condition)
    {
        var single = Print(condition);
        if (single.Length <= 100 || condition is not BinaryExpression { Operator: "AND" })
        {
            return single;
        }

        var parts = new List<string>();
        var current = condition;
        while (current is BinaryExpression { Operator: "AND" } and)
        {
            parts.Insert(0, Print(and.Right, 3));
            current = and.Left;
        }

        parts.Insert(0, Print(current, 2));
        return string.Join("\n  AND ", parts);
    }

    /// <param name="parent">Precedence of the surrounding operator; a looser expression gets parentheses.</param>
    private static string Print(LdqlExpression expression, int parent)
    {
        var (text, level) = expression switch
        {
            LiteralExpression { Value: null } => ("NULL", 9),
            LiteralExpression { Value: string s } => (Quote(s), 9),
            LiteralExpression { Value: bool b } => (b ? "TRUE" : "FALSE", 9),
            LiteralExpression { Value: TimeSpan t } => (DurationText.Format(t), 9),
            LiteralExpression { Value: double d } => (d.ToString("0.0###############", CultureInfo.InvariantCulture), d < 0 ? 7 : 9),
            LiteralExpression l => (Convert.ToString(l.Value, CultureInfo.InvariantCulture)!, 9),
            FieldExpression f => (PrintPath(f.Path), 9),
            CallExpression c => ($"{c.Function.ToLowerInvariant()}({string.Join(", ", c.Arguments.Select(a => Print(a, 0)))})", 9),
            NegateExpression n => ("-" + Print(n.Operand, 8), 7),
            NotExpression { Operand: IsNullExpression n } => ($"{Print(n.Operand, 5)} IS NOT NULL", 4),
            NotExpression { Operand: InExpression i } => ($"{Print(i.Operand, 5)} NOT IN ({string.Join(", ", i.Items.Select(x => Print(x, 0)))})", 4),
            NotExpression { Operand: BetweenExpression b } => ($"{Print(b.Operand, 5)} NOT BETWEEN {Print(b.Low, 5)} AND {Print(b.High, 5)}", 4),
            NotExpression { Operand: BinaryExpression b } when Level(b.Operator) == 4 && char.IsLetter(b.Operator[0]) =>
                ($"{Print(b.Left, 5)} NOT {b.Operator} {Print(b.Right, 5)}", 4),
            NotExpression n => ("NOT " + Print(n.Operand, 3), 3),
            IsNullExpression n => ($"{Print(n.Operand, 5)} IS NULL", 4),
            InExpression i => ($"{Print(i.Operand, 5)} IN ({string.Join(", ", i.Items.Select(x => Print(x, 0)))})", 4),
            BetweenExpression b => ($"{Print(b.Operand, 5)} BETWEEN {Print(b.Low, 5)} AND {Print(b.High, 5)}", 4),
            BinaryExpression b => PrintBinary(b),
            _ => throw new NotSupportedException($"{expression.GetType().Name} cannot be printed."),
        };
        return level < parent ? $"({text})" : text;
    }

    private static (string Text, int Level) PrintBinary(BinaryExpression b)
    {
        var level = Level(b.Operator);
        // Left-associative: the right side needs parentheses at the same level. Comparisons cannot be chained at all.
        return ($"{Print(b.Left, level == 4 ? 5 : level)} {b.Operator} {Print(b.Right, level + 1)}", level);
    }

    private static int Level(string op) => op switch
    {
        "OR" => 1,
        "AND" => 2,
        _ => OperatorTable.All.First(o => o.Name == op).Level switch
        {
            OperatorLevel.Comparison => 4,
            OperatorLevel.Sum => 5,
            _ => 6,
        },
    };

    private static string PrintPath(FieldPath path) => string.Concat(path.Segments.Select((s, i) =>
        s.IsIndex ? $"[{s.Index.ToString(CultureInfo.InvariantCulture)}]" : (i == 0 ? string.Empty : ".") + Name(s.Name!)));

    private static string List(IEnumerable<NamedExpression> items) =>
        string.Join(", ", items.Select(i => Print(i.Expression) + (i.Name is null ? string.Empty : $" AS {Name(i.Name)}")));

    private static string List(IEnumerable<FieldExpression> fields) => string.Join(", ", fields.Select(f => Print(f)));

    private static string Within(TimeSpan? within) => within is { } value ? $" WITHIN {DurationText.Format(value)}" : string.Empty;
}
