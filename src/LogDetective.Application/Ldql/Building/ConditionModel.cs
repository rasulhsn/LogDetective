using System.Globalization;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Syntax;

namespace LogDetective.Application.Ldql.Building;

/// <summary>A condition as the visual builder shows it: rows that are joined with AND or OR, possibly in groups.</summary>
public abstract record ConditionNode;

public sealed record ConditionGroup(bool MatchAll, IReadOnlyList<ConditionNode> Items) : ConditionNode;

/// <summary>One row: field, operator and value. <paramref name="Value"/> is the text of the value box.</summary>
public sealed record ConditionRow(string Field, string Operator, string Value) : ConditionNode;

/// <summary>A condition that has no visual form and is edited as text.</summary>
public sealed record ConditionText(string Expression) : ConditionNode;

/// <summary>Converts between conditions of the visual builder and the syntax tree. Nothing is lost in either direction.</summary>
public static class ConditionModel
{
    public const string IsNull = "is missing";
    public const string IsNotNull = "has a value";
    public const string In = "is one of";

    /// <summary>Operators of a row: the comparison operators of the language and the forms with a syntax of their own.</summary>
    public static readonly IReadOnlyList<string> Operators =
    [
        .. OperatorTable.All.Where(o => o.Level == OperatorLevel.Comparison).Select(o => o.Name).Distinct(),
        .. OperatorTable.All.Where(o => o.Level == OperatorLevel.Comparison && char.IsLetter(o.Name[0])).Select(o => "NOT " + o.Name),
        In, "NOT " + In, IsNull, IsNotNull,
    ];

    public static bool NeedsValue(string op) => op is not (IsNull or IsNotNull);

    public static ConditionNode FromExpression(LdqlExpression expression) => expression switch
    {
        BinaryExpression { Operator: "AND" or "OR" } b => new ConditionGroup(b.Operator == "AND", Flatten(b, b.Operator).Select(FromExpression).ToList()),
        NotExpression n when Row(n.Operand, negated: true) is { } row => row,
        _ => Row(expression, negated: false) ?? (ConditionNode)new ConditionText(Printer.Print(expression)),
    };

    /// <returns>The condition, or null for an empty group.</returns>
    /// <exception cref="FormatException">A row or a text is not valid.</exception>
    public static LdqlExpression? ToExpression(ConditionNode node)
    {
        switch (node)
        {
            case ConditionGroup group:
                var parts = group.Items.Select(ToExpression).OfType<LdqlExpression>().ToList();
                return parts.Count == 0 ? null : parts.Aggregate((a, b) => new BinaryExpression(group.MatchAll ? "AND" : "OR", a, b));
            case ConditionText text:
                return ParseExpression(text.Expression);
            case ConditionRow row:
                return ToExpression(row);
            default:
                throw new NotSupportedException(node.GetType().Name);
        }
    }

    private static LdqlExpression ToExpression(ConditionRow row)
    {
        var field = ParseExpression(row.Field);
        switch (row.Operator)
        {
            case IsNull:
                return new IsNullExpression(field);
            case IsNotNull:
                return new NotExpression(new IsNullExpression(field));
        }

        var negated = row.Operator.StartsWith("NOT ", StringComparison.Ordinal);
        var op = negated ? row.Operator[4..] : row.Operator;
        LdqlExpression condition = op == In
            ? new InExpression(field, row.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(v => (LdqlExpression)ParseValue(v)).ToList() is { Count: > 0 } values
                ? values
                : throw new FormatException($"Enter one or more values for '{row.Field}', separated by commas."))
            : new BinaryExpression(op, field, char.IsLetter(op[0]) ? new LiteralExpression(Unquote(row.Value) ?? row.Value) : ParseValue(row.Value));
        return negated ? new NotExpression(condition) : condition;
    }

    private static ConditionRow? Row(LdqlExpression expression, bool negated)
    {
        var prefix = negated ? "NOT " : string.Empty;
        return expression switch
        {
            IsNullExpression { Operand: FieldExpression f } => new ConditionRow(Printer.Print(f), negated ? IsNotNull : IsNull, string.Empty),
            InExpression { Operand: FieldExpression f } i when i.Items.All(IsListValue) =>
                new ConditionRow(Printer.Print(f), prefix + In, string.Join(", ", i.Items.Cast<LiteralExpression>().Select(PrintValue))),
            BinaryExpression { Left: FieldExpression f, Right: LiteralExpression { Value: not null } value } b
                when (!negated || char.IsLetter(b.Operator[0])) && b.Operator is not ("AND" or "OR") && IsComparison(b.Operator) && (!char.IsLetter(b.Operator[0]) || value.Value is string) =>
                new ConditionRow(Printer.Print(f), prefix + b.Operator, char.IsLetter(b.Operator[0]) && Unquote((string)value.Value) is null ? (string)value.Value : PrintValue(value)),
            _ => null,
        };
    }

    private static bool IsListValue(LdqlExpression e) => e is LiteralExpression { Value: not null } l && !(l.Value is string s && s.Contains(',', StringComparison.Ordinal));

    private static bool IsComparison(string op) => OperatorTable.All.Any(o => o.Name == op && o.Level == OperatorLevel.Comparison);

    private static IEnumerable<LdqlExpression> Flatten(LdqlExpression expression, string op) => expression is BinaryExpression b && b.Operator == op
        ? Flatten(b.Left, op).Append(b.Right)
        : [expression];

    /// <summary>A value box holds plain text; numbers, durations, TRUE and FALSE keep their type. Quotes force text.</summary>
    private static LiteralExpression ParseValue(string text)
    {
        var value = text.Trim();
        if (Unquote(value) is { } quoted)
        {
            return new LiteralExpression(quoted);
        }

        if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l))
        {
            return new LiteralExpression(l);
        }

        if (value.Length > 0 && (char.IsAsciiDigit(value[0]) || value[0] == '-') && value.Contains('.', StringComparison.Ordinal) &&
            double.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d))
        {
            return new LiteralExpression(d);
        }

        return value.ToUpperInvariant() switch
        {
            "TRUE" => new LiteralExpression(true),
            "FALSE" => new LiteralExpression(false),
            _ when value.Length > 0 && char.IsAsciiDigit(value[0]) && DurationText.TryParse(value, out var duration) => new LiteralExpression(duration),
            _ => new LiteralExpression(value),
        };
    }

    private static string PrintValue(LiteralExpression literal) =>
        literal.Value is string s && ParseValue(s).Value is string parsed && parsed == s ? s : Printer.Print(literal);

    private static string? Unquote(string text)
    {
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"')
        {
            return null;
        }

        var bag = new DiagnosticBag(text);
        return Lexer.Tokenize(text, bag) is [{ Kind: TokenKind.Text } token, _] && !bag.HasErrors ? token.Text : null;
    }

    private static LdqlExpression ParseExpression(string text)
    {
        var (expression, diagnostics) = Parser.ParseExpression(text);
        return expression is not null && !diagnostics.Any(d => d.Severity == LdqlSeverity.Error)
            ? expression
            : throw new FormatException(string.IsNullOrWhiteSpace(text) ? "A condition has no field." : $"'{text}': {diagnostics.FirstOrDefault()?.Message}");
    }
}
