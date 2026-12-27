using LogDetective.Application.Ldql.Editing;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.ViewModels.Builder;

namespace LogDetective.Desktop.Tests;

public class QueryBuilderTests
{
    public static TheoryData<string> Queries => [.. QueryTemplates.All.Select(t => t.Text), .. ClauseTable.All.Select(c => "FROM all_sources\n" + c.Template),
        """
        FROM "a b", c
        LET x = number(y) / 2, z = lower(service)
        SEQUENCE BY correlation_id, trace_id WITHIN 5m TOLERANCE 50ms OVERLAPPING STRICT
          "start" AS s
          THEN ALL OF ("a" THEN "b", (level >= "Error" OR x > 2) REPEAT 2 TO 3)
          THEN NOT "cancel"
          THEN OPTIONAL (service = "x" AND message MATCHES "\d+") WITHIN 3s
          THEN ANY OF ("c", "d")
          FIND OUT_OF_ORDER
        """];

    [Theory]
    [MemberData(nameof(Queries))]
    public void Shows_every_query_without_changing_it(string text)
    {
        var query = Parser.Parse(text).Query;
        var builder = new QueryBuilderViewModel();
        builder.Load(query, ["a b", "c", "d"]);
        Assert.Equal(Printer.Print(query), Printer.Print(builder.Build()!));
    }

    [Fact]
    public void Writes_the_text_after_each_valid_change_only()
    {
        var builder = new QueryBuilderViewModel();
        var texts = new List<string>();
        builder.TextChanged += (_, t) => texts.Add(t);
        builder.Load(Parser.Parse("FROM all_sources WHERE service = \"api\"").Query, ["app"]);
        Assert.Empty(texts);

        var where = (WhereClauseViewModel)builder.Clauses[0];
        var row = (ConditionRowViewModel)where.Condition.Items[0];
        row.Value = "orders";
        Assert.Equal("FROM all_sources\nWHERE service = \"orders\"", texts[^1]);

        var count = texts.Count;
        row.Field = "a b c";
        Assert.Equal(count, texts.Count);
        Assert.NotNull(where.Error);
        Assert.NotNull(builder.Error);

        row.Field = "host";
        Assert.Null(where.Error);
        builder.Sources[0].IsIncluded = true;
        Assert.StartsWith("FROM \"app\"", texts[^1]);
    }

    [Fact]
    public void Removed_steps_no_longer_affect_the_query()
    {
        var builder = new QueryBuilderViewModel();
        builder.Load(Parser.Parse("LIMIT 5 LIMIT 6").Query, []);
        var removed = (LimitClauseViewModel)builder.Clauses[0];
        removed.DeleteCommand.Execute(null);
        var changes = 0;
        builder.TextChanged += (_, _) => changes++;
        removed.Count = 99;
        Assert.Equal(0, changes);
        Assert.Equal("FROM all_sources\nLIMIT 6", Printer.Print(builder.Build()!));
    }
}

[Collection("ui")]
public class QueryPageTests(UiHost ui)
{
    [Fact]
    public Task Runs_a_query_and_shows_rows_plan_and_completeness() => ui.RunAsync(async () =>
    {
        ui.Main.GoQueryCommand.Execute(null);
        var page = ui.Get<QueryViewModel>();
        await page.OpenAsync("FROM all_sources WHERE level >= \"Warning\" GROUP BY service AGGREGATE max(duration) AS slowest ORDER BY count DESC", run: true);
        await ui.DrawAsync("query-group");
        Assert.Equal(["service", "count", "slowest"], page.Columns.Select(c => c.Name));
        Assert.Equal("payments", page.Rows[0].Values[0]);
        Assert.Empty(page.Problems);
        Assert.Equal(StatusKind.Success, page.StatusKind);
        Assert.Contains(page.Plan, p => p.Title == "Group");
        Assert.Contains(page.Session.History, h => h.Query.Ldql is not null);
    });

    [Fact]
    public Task Shows_the_evidence_of_an_incomplete_sequence() => ui.RunAsync(async () =>
    {
        ui.Main.GoQueryCommand.Execute(null);
        var page = ui.Get<QueryViewModel>();
        await page.OpenAsync("FROM all_sources\nSEQUENCE BY correlation_id WITHIN 10s\n  \"received\" AS received\n  THEN \"Payment completed\" AS paid\n  THEN \"shipped\" AS shipped\n  FIND INCOMPLETE", run: true);
        Assert.NotEmpty(page.Rows);
        page.SelectedRow = page.Rows[0];
        page.SelectedStep = page.SequenceDetail!.Steps[0];
        await ui.DrawAsync("query-sequence");
        Assert.Contains(page.SequenceDetail.Steps, s => s.State == "not observed");
        Assert.NotNull(page.Detail);
    });

    [Fact]
    public Task Marks_errors_and_does_not_run() => ui.RunAsync(async () =>
    {
        ui.Main.GoQueryCommand.Execute(null);
        var page = ui.Get<QueryViewModel>();
        await page.OpenAsync("FROM all_sources\nWHERE lvl >= \"Error\" AND\nLIMT 5", run: true);
        await ui.DrawAsync("query-errors");
        Assert.True(page.HasErrors);
        Assert.Contains(page.Diagnostics, d => d.Line == 3);
        page.IsVisual = true;
        Assert.False(page.IsVisual);
    });

    [Fact]
    public Task Text_and_builder_show_the_same_query() => ui.RunAsync(async () =>
    {
        ui.Main.GoQueryCommand.Execute(null);
        var page = ui.Get<QueryViewModel>();
        await page.OpenAsync(QueryTemplates.All.First(t => t.Text.Contains("SEQUENCE")).Text + "\nLIMIT 10", run: false);
        page.IsVisual = true;
        await ui.DrawAsync("query-builder-sequence");
        ((LimitClauseViewModel)page.Builder.Clauses[1]).Count = 20;
        Assert.EndsWith("LIMIT 20", page.Text);
        await page.OpenAsync("FROM all_sources WHERE (service = \"orders\" OR message CONTAINS \"paid\") AND duration > 100ms GROUP BY service, template AGGREGATE max(duration) AS slowest ORDER BY count DESC LIMIT 5", run: true);
        await ui.DrawAsync("query-builder");
        Assert.Equal(4, page.Builder.Clauses.Count);
        page.IsVisual = false;
    });

    [Fact]
    public Task Records_can_be_opened_on_the_other_pages() => ui.RunAsync(async () =>
    {
        ui.Main.GoQueryCommand.Execute(null);
        var page = ui.Get<QueryViewModel>();
        await page.OpenAsync("FROM all_sources WHERE level = \"Error\"", run: true);
        page.OpenInExplorerCommand.Execute(null);
        await ui.DrawAsync("explorer");
        Assert.Same(ui.Get<LogExplorerViewModel>(), ui.Main.CurrentPage);
        Assert.Equal(page.Rows.Count, ui.Main.Explorer.Entries.Count);
    });
}
