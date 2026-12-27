using LogDetective.Application.Queries;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;

namespace LogDetective.Application.Tests;

public class QueryPlannerLookbackTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly LogSourceCapabilities Remote = new()
    {
        SupportsServerSideFiltering = true,
        SupportsTimeFiltering = true,
        SupportsFullTextSearch = true,
        DefaultLookback = TimeSpan.FromHours(24),
    };

    [Fact]
    public void Remote_source_without_time_range_uses_default_lookback_and_says_so()
    {
        var planned = new QueryPlanner(new FixedTime(Now)).Plan("s", Remote, new LogQuery());

        Assert.Equal(Now.AddHours(-24), planned.RemoteQuery.From);
        Assert.Contains(planned.Plan.Notes, n => n.Contains("24", StringComparison.Ordinal));
    }

    [Fact]
    public void Explicit_time_range_is_kept()
    {
        var from = Now.AddDays(-7);

        var planned = new QueryPlanner(new FixedTime(Now)).Plan("s", Remote, new LogQuery { From = from });

        Assert.Equal(from, planned.RemoteQuery.From);
    }

    [Fact]
    public void Native_query_is_not_restricted_by_lookback()
    {
        var planned = new QueryPlanner(new FixedTime(Now)).Plan("s", Remote, new LogQuery { NativeQuery = "{app=\"x\"}" });

        Assert.Null(planned.RemoteQuery.From);
    }

    [Fact]
    public void Regex_search_stays_local_when_source_cannot_run_it()
    {
        var planned = new QueryPlanner(new FixedTime(Now)).Plan("s", Remote, new LogQuery { SearchText = "a.+b", SearchMode = SearchMode.Regex });

        Assert.Null(planned.RemoteQuery.SearchText);
        Assert.Equal("a.+b", planned.LocalResidual.SearchText);
        Assert.Equal(SearchMode.Regex, planned.LocalResidual.SearchMode);
    }
}
