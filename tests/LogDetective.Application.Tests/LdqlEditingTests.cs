using LogDetective.Application.Definitions;
using LogDetective.Application.Ldql.Building;
using LogDetective.Application.Ldql.Editing;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Application.Masking;
using LogDetective.Application.Queries;
using LogDetective.Application.Sources;
using LogDetective.Domain.Fields;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogDetective.Application.Tests;

public class LdqlEditingTests
{
    private readonly WorkspaceDefinitions _definitions = new();
    private readonly LdqlEngine _engine;

    public LdqlEditingTests()
    {
        var connector = new FakeConnector(FakeConnector.DefaultProviderId, (id, _, ct) => FakeConnector.Generate(id, 0, _ => null!, cancellationToken: ct));
        var masker = new SensitiveDataMasker();
        _engine = new LdqlEngine(new QueryOrchestrator(new ConnectorRegistry([connector]), new QueryPlanner(), new QueryExecutionOptions(), masker, NullLogger<QueryOrchestrator>.Instance),
            _definitions, masker, TimeProvider.System);
        _definitions.Use(Workspace.Create("w", DateTimeOffset.UtcNow) with { VirtualFields = [new VirtualField { Id = "1", Name = "order_total", Expression = "number(total)" }] });
    }

    /// <summary>The caret is where the '|' is.</summary>
    private CompletionResult Complete(string marked)
    {
        var caret = marked.IndexOf('|');
        return new CompletionProvider(_engine, _definitions).Complete(marked.Remove(caret, 1), caret,
            new CompletionContext([TestData.Source("orders api"), TestData.Source("billing")], ["OrderId", "Level"]));
    }

    [Theory]
    [InlineData("|", "FROM", "WHERE")]
    [InlineData("FROM |", "all_sources", "orders api")]
    [InlineData("FROM all_sources |", "WHERE", "GROUP BY")]
    [InlineData("FROM all_sources WHERE |", "service", "order_total")]
    [InlineData("FROM all_sources WHERE |", "OrderId", "regex_extract")]
    [InlineData("WHERE service |", "=", "CONTAINS")]
    [InlineData("WHERE service |", "IS NULL", "AND")]
    [InlineData("WHERE service = \"a\" |", "AND", "GROUP BY")]
    [InlineData("WHERE level >= |", "Error", "Warning")]
    [InlineData("WHERE level >= \"Er|", "Error", "Error")]
    [InlineData("WHERE (service = \"a\" OR |", "host", "lower")]
    [InlineData("GROUP |", "BY", "BY")]
    [InlineData("GROUP BY service |", "AGGREGATE", "ORDER BY")]
    [InlineData("GROUP BY service AGGREGATE |", "max", "percentile")]
    [InlineData("GROUP BY service AGGREGATE max(|", "timestamp", "duration")]
    [InlineData("GROUP BY service ORDER BY |", "count", "service")]
    [InlineData("GROUP BY service ORDER BY count |", "DESC", "LIMIT")]
    [InlineData("EXTRACT order_id FROM message USING |", "REGEX", "JSONPATH")]
    [InlineData("LET total = number(x) WHERE |", "total", "message")]
    [InlineData("SEQUENCE BY |", "correlation_id", "trace_id")]
    [InlineData("SEQUENCE BY correlation_id |", "WITHIN", "OPTIONAL")]
    [InlineData("SEQUENCE BY correlation_id \"a\" |", "THEN", "FIND")]
    [InlineData("SEQUENCE BY correlation_id \"a\" THEN \"b\" FIND |", "INCOMPLETE", "OUT_OF_ORDER")]
    [InlineData("SEQUENCE BY correlation_id (|", "message", "level")]
    public void Suggests_what_can_follow(string text, string first, string second)
    {
        var labels = Complete(text).Items.Select(i => i.Label).ToList();
        Assert.Contains(first, labels);
        Assert.Contains(second, labels);
    }

    [Theory]
    [InlineData("WHERE message CONTAINS \"ab|")]
    [InlineData("WHERE service = 'x' -- comm|")]
    [InlineData("LIMIT 1|")]
    [InlineData("LET |")]
    public void Suggests_nothing_where_only_the_user_knows(string text) => Assert.Empty(Complete(text).Items);

    [Fact]
    public void Columns_replace_fields_after_grouping()
    {
        var labels = Complete("FROM all_sources GROUP BY service WHERE |").Items.Where(i => i.Kind == CompletionKind.Field).Select(i => i.Label);
        Assert.Equal(["service", "count"], labels);
    }

    [Fact]
    public void Replaces_the_word_being_typed_and_puts_prefix_matches_first()
    {
        var result = Complete("WHERE span_i|");
        Assert.Equal(new TextSpan(6, 6), result.Replace);
        Assert.Equal("span_id", result.Items[0].Label);
        Assert.Contains(result.Items, i => i.Label == "parent_span_id");
        Assert.DoesNotContain(result.Items, i => i.Label == "service");
    }

    [Fact]
    public void Every_template_is_a_valid_query()
    {
        foreach (var template in QueryTemplates.All)
        {
            var analysis = _engine.Analyze(template.Text, [TestData.Source("app")]);
            Assert.True(analysis.IsValid, $"{template.Name}: {string.Join(" ", analysis.Diagnostics)}");
        }
    }

    [Fact]
    public void Every_clause_template_is_valid()
    {
        foreach (var clause in ClauseTable.All)
        {
            Assert.Empty(Parser.Parse(clause.Template).Diagnostics);
        }
    }

    [Fact]
    public void Classifies_tokens()
    {
        const string text = "WHERE lower(service.where) = \"a\" -- note\nLIMIT 5";
        var classes = Classifier.Classify(text).Select(s => (text.Substring(s.Span.Start, s.Span.Length), s.Class)).ToList();
        Assert.Equal(
        [
            ("WHERE", TokenClass.Keyword), ("lower", TokenClass.Function), ("(", TokenClass.Operator), ("service", TokenClass.Name), (".", TokenClass.Operator),
            ("where", TokenClass.Name), (")", TokenClass.Operator), ("=", TokenClass.Operator), ("\"a\"", TokenClass.Text), ("-- note", TokenClass.Comment),
            ("LIMIT", TokenClass.Keyword), ("5", TokenClass.Number),
        ], classes);
    }

    [Theory]
    [InlineData("service = \"api\"")]
    [InlineData("service = \"42\"")]
    [InlineData("status >= 500 AND duration > 5s")]
    [InlineData("message CONTAINS \"time, out\" OR message NOT CONTAINS \"\\\"x\\\"\"")]
    [InlineData("message CONTAINS \"42\"")]
    [InlineData("level IN (\"Error\", \"Critical\") AND NOT (a = 1 OR b = TRUE)")]
    [InlineData("a NOT IN (1, 2.5, \"3\") AND b IS NULL AND c IS NOT NULL")]
    [InlineData("(a = 1 OR b = 2) AND (c = 3 OR lower(d) = \"x\")")]
    [InlineData("a BETWEEN 1 AND 2 OR a == \"X\" OR a != -1")]
    [InlineData("`odd name`.sub MATCHES \"\\d+\\.x\"")]
    [InlineData("a = \"x,y\" AND a IN (\"x,y\", \"z\")")]
    [InlineData("a = b AND a = NULL")]
    [InlineData("a = \"\" AND a = \" x \" AND a = \"5m\" AND a = \"true\"")]
    public void Conditions_survive_the_visual_builder(string condition)
    {
        var expression = Parser.ParseExpression(condition).Expression!;
        var rebuilt = ConditionModel.ToExpression(ConditionModel.FromExpression(expression))!;
        Assert.Equal(Printer.Print(expression), Printer.Print(rebuilt));
    }

    [Fact]
    public void Builder_reports_rows_that_are_not_valid()
    {
        Assert.Null(ConditionModel.ToExpression(new ConditionGroup(true, [])));
        Assert.Throws<FormatException>(() => ConditionModel.ToExpression(new ConditionRow("", "=", "1")));
        Assert.Throws<FormatException>(() => ConditionModel.ToExpression(new ConditionRow("a", ConditionModel.In, " , ")));
        Assert.Throws<FormatException>(() => ConditionModel.ToExpression(new ConditionText("a = ")));
    }
}
