using LogDetective.Application.Common;
using LogDetective.Application.Queries;
using LogDetective.Application.Search;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;

namespace LogDetective.Application.Tests;

public class LocalQueryFilterTests
{
    [Fact]
    public void Empty_query_matches_everything()
    {
        var filter = LocalQueryFilter.Compile(new LogQuery());
        Assert.True(filter.IsEmpty);
        Assert.True(filter.Matches(TestData.Entry()));
    }

    [Theory]
    [InlineData("payment", false, true)]
    [InlineData("PAYMENT", false, true)]
    [InlineData("PAYMENT", true, false)]
    [InlineData("Payment", true, true)]
    public void Text_search_honours_case_sensitivity(string text, bool caseSensitive, bool expected)
    {
        var filter = LocalQueryFilter.Compile(new LogQuery { SearchText = text, CaseSensitive = caseSensitive });
        Assert.Equal(expected, filter.Matches(TestData.Entry("Payment declined")));
    }

    [Fact]
    public void Text_search_covers_attributes_and_identifiers()
    {
        var filter = LocalQueryFilter.Compile(new LogQuery { SearchText = "cust-77" });
        Assert.True(filter.Matches(TestData.Entry("x", attributes: new Dictionary<string, object?> { ["customer"] = "cust-77" })));
        Assert.True(filter.Matches(TestData.Entry("x", correlationId: "cust-77")));
        Assert.False(filter.Matches(TestData.Entry("x")));
    }

    [Fact]
    public void Regex_search_works_and_invalid_regex_is_rejected()
    {
        var filter = LocalQueryFilter.Compile(new LogQuery { SearchText = @"order \d{3}\b", SearchMode = SearchMode.Regex });
        Assert.True(filter.Matches(TestData.Entry("order 123 failed")));
        Assert.False(filter.Matches(TestData.Entry("order 12 failed")));

        var ex = Assert.Throws<QueryValidationException>(() =>
            LocalQueryFilter.Compile(new LogQuery { SearchText = "([a-z", SearchMode = SearchMode.Regex }));
        Assert.Contains("invalid regular expression", ex.Errors[0]);
    }

    [Fact]
    public void Time_range_excludes_undated_records()
    {
        var now = DateTimeOffset.UtcNow;
        var filter = LocalQueryFilter.Compile(new LogQuery { From = now.AddMinutes(-5), To = now });

        Assert.True(filter.Matches(TestData.Entry(timestamp: now.AddMinutes(-1))));
        Assert.False(filter.Matches(TestData.Entry(timestamp: now.AddMinutes(-10))));
        Assert.False(filter.Matches(TestData.Entry(timestamp: null)));
    }

    [Fact]
    public void Time_range_compares_instants_across_offsets()
    {
        var utc = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
        var filter = LocalQueryFilter.Compile(new LogQuery { From = utc });
        // 12:30 at +04:00 is 08:30 UTC: before the range start.
        Assert.False(filter.Matches(TestData.Entry(timestamp: new DateTimeOffset(2026, 12, 4, 12, 30, 0, TimeSpan.FromHours(4)))));
    }

    [Fact]
    public void Severity_filter_includes_only_selected()
    {
        var filter = LocalQueryFilter.Compile(new LogQuery { Severities = new HashSet<LogSeverity> { LogSeverity.Error, LogSeverity.Critical } });
        Assert.True(filter.Matches(TestData.Entry(severity: LogSeverity.Critical)));
        Assert.False(filter.Matches(TestData.Entry(severity: LogSeverity.Warning)));
    }

    [Fact]
    public void Correlation_value_matches_any_identifier_field()
    {
        var filter = LocalQueryFilter.Compile(new LogQuery { CorrelationValue = "ABC-1" });
        Assert.True(filter.Matches(TestData.Entry(correlationId: "ABC-1")));
        Assert.True(filter.Matches(TestData.Entry(attributes: new Dictionary<string, object?> { ["RequestId"] = "ABC-1" })));
        Assert.False(filter.Matches(TestData.Entry(correlationId: "ABC-2")));
    }

    [Theory]
    [InlineData(FilterOperator.Equals, "checkout", true)]
    [InlineData(FilterOperator.NotEquals, "checkout", false)]
    [InlineData(FilterOperator.Contains, "heck", true)]
    [InlineData(FilterOperator.StartsWith, "check", true)]
    [InlineData(FilterOperator.Regex, "^ch.*t$", true)]
    [InlineData(FilterOperator.Exists, null, true)]
    [InlineData(FilterOperator.NotExists, null, false)]
    public void Field_filters_on_well_known_fields(FilterOperator op, string? value, bool expected)
    {
        var filter = LocalQueryFilter.Compile(new LogQuery { Filters = [new LogFilter("ServiceName", op, value)] });
        Assert.Equal(expected, filter.Matches(TestData.Entry(service: "checkout")));
    }

    [Fact]
    public void Numeric_comparison_on_attributes()
    {
        var filter = LocalQueryFilter.Compile(new LogQuery { Filters = [new LogFilter("elapsedMs", FilterOperator.GreaterThanOrEqual, "500")] });
        Assert.True(filter.Matches(TestData.Entry(attributes: new Dictionary<string, object?> { ["elapsedMs"] = 1200L })));
        Assert.False(filter.Matches(TestData.Entry(attributes: new Dictionary<string, object?> { ["elapsedMs"] = 80L })));
    }

    [Fact]
    public void Validation_rejects_inverted_time_range()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.NotEmpty(LocalQueryFilter.Validate(new LogQuery { From = now, To = now.AddHours(-1) }));
    }
}

public class QueryPlannerTests
{
    private readonly QueryPlanner _planner = new();

    [Fact]
    public void Local_source_executes_everything_locally()
    {
        var planned = _planner.Plan("s", new LogSourceCapabilities { IsLocal = true },
            new LogQuery { SearchText = "x", Severities = new HashSet<LogSeverity> { LogSeverity.Error } });

        Assert.Equal(QueryExecutionMode.Local, planned.Plan.Mode);
        Assert.Equal(QuerySupport.FullySupported, planned.Plan.Support);
        Assert.Equal(2, planned.Plan.LocalConditions.Count);
        Assert.Null(planned.RemoteQuery.SearchText);
    }

    [Fact]
    public void Native_query_on_local_source_is_unsupported_not_ignored()
    {
        var planned = _planner.Plan("s", new LogSourceCapabilities { IsLocal = true }, new LogQuery { NativeQuery = "{app=\"x\"}" });
        Assert.Equal(QuerySupport.Unsupported, planned.Plan.Support);
        Assert.False(planned.CanExecute);
    }

    [Fact]
    public void Fully_capable_remote_source_runs_remotely()
    {
        var caps = new LogSourceCapabilities
        {
            SupportsTimeFiltering = true,
            SupportsSeverityFiltering = true,
            SupportsFullTextSearch = true,
            SupportsServerSideFiltering = true,
            ServerSideFilterFields = new HashSet<string> { "ServiceName" },
        };
        var planned = _planner.Plan("s", caps, new LogQuery
        {
            From = DateTimeOffset.UtcNow.AddHours(-1),
            SearchText = "x",
            Severities = new HashSet<LogSeverity> { LogSeverity.Error },
            Filters = [new LogFilter("ServiceName", FilterOperator.Equals, "api")],
        });

        Assert.Equal(QueryExecutionMode.Remote, planned.Plan.Mode);
        Assert.Equal(QuerySupport.FullySupported, planned.Plan.Support);
        Assert.Empty(planned.Plan.LocalConditions);
        Assert.Single(planned.RemoteQuery.Filters);
    }

    [Fact]
    public void Unsupported_filter_moves_to_local_residual_and_is_disclosed()
    {
        var caps = new LogSourceCapabilities { SupportsTimeFiltering = true, SupportsServerSideFiltering = true };
        var filter = new LogFilter("customer", FilterOperator.Equals, "42");
        var planned = _planner.Plan("s", caps, new LogQuery { Filters = [filter] });

        Assert.Equal(QuerySupport.PartiallySupported, planned.Plan.Support);
        Assert.Empty(planned.RemoteQuery.Filters);
        Assert.Contains(filter, planned.LocalResidual.Filters);
        Assert.Contains(filter.ToString(), planned.Plan.LocalConditions);
        Assert.NotEmpty(planned.Plan.Notes);
    }

    [Fact]
    public void Identifier_filter_is_looked_up_at_the_source_and_checked_again_locally()
    {
        var caps = new LogSourceCapabilities { SupportsIdentifierSearch = true };
        var filter = new LogFilter(WellKnownFields.TraceId, FilterOperator.Equals, "ab12cd34");
        var planned = _planner.Plan("s", caps, new LogQuery { Filters = [filter] });
        Assert.Equal("ab12cd34", planned.RemoteQuery.CorrelationValue);
        Assert.Empty(planned.RemoteQuery.Filters);
        Assert.Equal([filter], planned.LocalResidual.Filters);

        // Only an exact value can be looked up.
        planned = _planner.Plan("s", caps, new LogQuery { Filters = [filter with { Operator = FilterOperator.NotEquals }] });
        Assert.Null(planned.RemoteQuery.CorrelationValue);
        Assert.Single(planned.LocalResidual.Filters);
    }
}
