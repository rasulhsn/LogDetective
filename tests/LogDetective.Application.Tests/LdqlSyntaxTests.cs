using LogDetective.Application.Ldql.Syntax;

namespace LogDetective.Application.Tests;

public class LdqlSyntaxTests
{
    private static LdqlQuery ParseValid(string text)
    {
        var result = Parser.Parse(text);
        Assert.Empty(result.Diagnostics);
        return result.Query;
    }

    private static LdqlDiagnostic FirstError(string text)
    {
        var result = Parser.Parse(text);
        Assert.True(result.HasErrors, $"No error was reported for: {text}");
        return result.Diagnostics[0];
    }

    public static TheoryData<string> ValidQueries =>
    [
        """FROM all_sources WHERE level = "Error" AND service = "PaymentService" AND message CONTAINS "timeout" GROUP BY error_pattern ORDER BY count DESC LIMIT 100""",
        """FROM all_sources CORRELATE BY correlationId WHERE duration > 500ms""",
        """SEQUENCE BY correlationId WITHIN 30s "OrderCreated" THEN "PaymentStarted" THEN "PaymentCompleted" THEN "NotificationSent" FIND INCOMPLETE""",
        """FROM all_sources EXTRACT orderId FROM message USING REGEX "OrderId=(?<value>\d+)" WHERE orderId IS NOT NULL""",
        """FROM app, "my file.log" LAST 90s SELECT timestamp AS t, lower(service), a.b[0].`x-y`""",
        """SINCE "2026-12-01 08:00" UNTIL "2026-12-01 09:00" WHERE NOT (a = 1 OR b != 2) AND c NOT IN (1, 2.5) AND d BETWEEN 1 AND 3""",
        """WHERE a - (b - c) * 2 > -5 AND x NOT CONTAINS 'it''s' OR y IS NULL""".Replace("''", "\\'"),
        """LET s = number(elapsed) / 1000, u = -s GROUP BY bucket(timestamp, 5m) AS t AGGREGATE max(s) AS m, percentile(s, 95)""",
        """
        SEQUENCE BY a, b WITHIN 5m TOLERANCE 2s OVERLAPPING STRICT
          (level = "Error" OR message MATCHES "x\d") AS start REPEAT 2 TO 3
          THEN ALL OF ("a" THEN "b", OPTIONAL "c")
          THEN ANY OF ("d", "e" WITHIN 10s)
          THEN NOT "f"
          FIND OUT_OF_ORDER
        """,
        """WHERE order.id = 1 AND last = 2 AND limit = 3 ORDER BY group DESC, order.id""",
        """WHERE path = "C:\\new\\table" AND p MATCHES "\w+\\n" -- comment""",
    ];

    [Theory]
    [MemberData(nameof(ValidQueries))]
    public void Printing_and_parsing_again_gives_the_same_query(string text)
    {
        var printed = Printer.Print(ParseValid(text));
        Assert.Equal(printed, Printer.Print(ParseValid(printed)));
    }

    [Fact]
    public void Operator_precedence_is_and_before_or_and_product_before_sum()
    {
        var where = (WhereClause)ParseValid("WHERE a = 1 OR b = 2 AND c = 1 + 2 * 3").Clauses[0];
        var or = Assert.IsType<BinaryExpression>(where.Condition);
        Assert.Equal("OR", or.Operator);
        var and = Assert.IsType<BinaryExpression>(or.Right);
        Assert.Equal("AND", and.Operator);
        Assert.Equal("+", Assert.IsType<BinaryExpression>(Assert.IsType<BinaryExpression>(and.Right).Right).Operator);
    }

    [Theory]
    [InlineData("a - b - c", "a - b - c")]
    [InlineData("a - (b - c)", "a - (b - c)")]
    [InlineData("(a + b) * c", "(a + b) * c")]
    [InlineData("NOT (a = 1 AND b = 2)", "NOT (a = 1 AND b = 2)")]
    [InlineData("(a = 1) = TRUE", "(a = 1) = TRUE")]
    [InlineData("((a))", "a")]
    public void Printing_keeps_only_the_parentheses_that_matter(string text, string expected) =>
        Assert.Equal(expected, Printer.Print(Parser.ParseExpression(text).Expression!));

    [Theory]
    [InlineData("WHERE a = ", 1, 11, "end of the query")]
    [InlineData("WHERE a =\n  AND b", 2, 3, "AND")]
    [InlineData("LIMIT 0", 1, 7, "greater than zero")]
    [InlineData("LAST 5", 1, 6, "duration")]
    [InlineData("LAST 5parsecs", 1, 7, "duration unit")]
    [InlineData("WHERE a = \"open", 1, 11, "not closed")]
    [InlineData("SEQUENCE BY id \"a\" THEN \"b\"", 1, 28, "FIND")]
    [InlineData("SEQUENCE BY id ALL OF (\"a\") FIND ANY", 1, 16, "two branches")]
    [InlineData("DELETE FROM logs", 1, 1, "DELETE")]
    [InlineData("WHERE a = 1; DROP TABLE x", 1, 12, "';'")]
    [InlineData("WHERE (a = 1", 1, 13, "')'")]
    public void Errors_have_a_position_and_name_the_problem(string text, int line, int column, string expected)
    {
        var error = FirstError(text);
        Assert.Equal((line, column), (error.Line, error.Column));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void Parsing_continues_after_an_error()
    {
        var result = Parser.Parse("WHERE = 1\nGROUP service\nORDER BY count\nLIMIT x");
        Assert.Equal(3, result.Diagnostics.Count);
        Assert.IsType<OrderClause>(Assert.Single(result.Query.Clauses));
    }

    [Fact]
    public void Deep_nesting_is_an_error_and_not_a_crash()
    {
        Assert.Contains("nested", FirstError("WHERE " + new string('(', 100_000) + "1").Message);
        Assert.Contains("nested", FirstError("WHERE " + string.Concat(Enumerable.Repeat("NOT ", 100_000)) + "a").Message);
    }

    [Fact]
    public void Random_input_never_throws()
    {
        var random = new Random(42);
        string[] parts = ["FROM", "WHERE", "GROUP", "BY", "SEQUENCE", "(", ")", "\"", "'", "`", "a", "1", "5m", ".", "[", "]", ",", "=", "NOT", "THEN", "FIND", "ANY", "OF", "\\", "/*", "--", "\n", "é", "\0", "LET", "ORDER"];
        for (var i = 0; i < 5_000; i++)
        {
            Parser.Parse(string.Join(random.Next(2) == 0 ? " " : "", Enumerable.Range(0, random.Next(1, 25)).Select(_ => parts[random.Next(parts.Length)])));
        }
    }
}
