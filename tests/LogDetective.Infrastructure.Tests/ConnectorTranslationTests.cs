using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Common;
using LogDetective.Infrastructure.Databases;
using LogDetective.Application.Sources;
using LogDetective.Infrastructure.Databases.PostgreSql;
using LogDetective.Infrastructure.Databases.QueryExecution;
using LogDetective.Infrastructure.Databases.SqlServer;
using LogDetective.Infrastructure.Docker;
using LogDetective.Infrastructure.Elasticsearch;
using LogDetective.Infrastructure.Loki;
using LogDetective.Infrastructure.Remote;
using LogDetective.Infrastructure.WindowsEventLog;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LogDetective.Infrastructure.Tests;

public sealed class IdentifierVariantsTests
{
    [Fact]
    public void Guid_yields_dashed_and_compact_spellings()
    {
        var variants = IdentifierVariants.For("{6F9619FF-8B86-D011-B42D-00C04FC964FF}");

        Assert.Contains("6f9619ff-8b86-d011-b42d-00c04fc964ff", variants);
        Assert.Contains("6f9619ff8b86d011b42d00c04fc964ff", variants);
    }

    [Fact]
    public void Case_sensitive_variants_include_upper_case()
    {
        var variants = IdentifierVariants.ForCaseSensitive("abc-1");

        Assert.Contains("abc-1", variants);
        Assert.Contains("ABC-1", variants);
    }
}

public sealed class LokiQueryTranslatorTests
{
    [Fact]
    public void Case_insensitive_text_becomes_escaped_regex_line_filter()
    {
        var logQl = LokiQueryTranslator.Translate("{app=\"api\"}", new LogQuery { SearchText = "a.b (x)" });

        Assert.Equal("{app=\"api\"} |~ \"(?i)a\\\\.b \\\\(x\\\\)\"", logQl);
    }

    [Fact]
    public void Case_sensitive_text_uses_contains_filter_and_quotes_safely()
    {
        var logQl = LokiQueryTranslator.Translate("{app=\"api\"}", new LogQuery { SearchText = "say \"hi\"", CaseSensitive = true });

        Assert.Equal("{app=\"api\"} |= \"say \\\"hi\\\"\"", logQl);
    }

    [Fact]
    public void Correlation_searches_every_identifier_spelling()
    {
        var logQl = LokiQueryTranslator.Translate("{app=\"api\"}", new LogQuery { CorrelationValue = "6F9619FF-8B86-D011-B42D-00C04FC964FF" });

        Assert.Contains("6f9619ff-8b86-d011-b42d-00c04fc964ff", logQl);
        Assert.Contains("6f9619ff8b86d011b42d00c04fc964ff", logQl);
    }

    [Fact]
    public void Native_query_is_used_verbatim()
    {
        var logQl = LokiQueryTranslator.Translate("{app=\"api\"}", new LogQuery { NativeQuery = " {job=\"x\"} |= \"y\" ", SearchText = "ignored" });

        Assert.Equal("{job=\"x\"} |= \"y\"", logQl);
    }

    [Theory]
    [InlineData("{app=\"api\"}", true)]
    [InlineData("app=api", false)]
    [InlineData("", false)]
    public void Recognizes_stream_selectors(string text, bool expected) =>
        Assert.Equal(expected, LokiQueryTranslator.IsSelector(text));

    [Fact]
    public void Nanosecond_conversion_round_trips()
    {
        var ts = new DateTimeOffset(2026, 3, 1, 12, 0, 0, 123, TimeSpan.Zero);

        Assert.Equal(ts, LokiQueryTranslator.FromUnixNanoseconds(LokiQueryTranslator.ToUnixNanoseconds(ts)));
    }
}

public sealed class ElasticsearchQueryBuilderTests
{
    private static readonly ElasticsearchSearchOptions Options = new() { TimestampField = "@timestamp", LevelField = "log.level", PageSize = 50 };

    [Fact]
    public void Builds_time_range_and_level_terms_as_filters()
    {
        var query = new LogQuery
        {
            From = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(4)),
            To = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            Severities = new HashSet<LogSeverity> { LogSeverity.Error },
        };

        var body = JsonNode.Parse(ElasticsearchQueryBuilder.Build(query, Options))!;
        var filter = body["query"]!["bool"]!["filter"]!.AsArray();

        Assert.Equal("2025-12-31T20:00:00.000Z", (string?)filter[0]!["range"]!["@timestamp"]!["gte"]);
        var levels = filter[1]!["terms"]!["log.level"]!.AsArray().Select(n => (string?)n).ToList();
        Assert.Contains("error", levels);
        Assert.Contains("ERROR", levels);
        Assert.Contains("Error", levels);
        Assert.Equal(50, (int?)body["size"]);
    }

    [Fact]
    public void Pit_adds_tiebreaker_and_search_after()
    {
        var options = Options with { PitId = "pit-1", SearchAfter = new JsonArray(1700000000000L, 42) };

        var body = JsonNode.Parse(ElasticsearchQueryBuilder.Build(new LogQuery(), options))!;

        Assert.Equal("pit-1", (string?)body["pit"]!["id"]);
        Assert.Equal("desc", (string?)body["sort"]![1]!["_shard_doc"]);
        Assert.Equal(42, (int?)body["search_after"]![1]);
    }

    [Fact]
    public void Text_is_escaped_inside_phrase()
    {
        var body = ElasticsearchQueryBuilder.Build(new LogQuery { SearchText = "say \"hi\"" }, Options);
        var must = JsonNode.Parse(body)!["query"]!["bool"]!["must"]!.AsArray();

        Assert.Equal("\"say \\\"hi\\\"\"", (string?)must[0]!["query_string"]!["query"]);
    }

    [Fact]
    public void Invalid_native_dsl_is_a_query_syntax_error()
    {
        var ex = Assert.Throws<LogSourceException>(() => ElasticsearchQueryBuilder.Build(new LogQuery { NativeQuery = "{oops" }, Options));

        Assert.Equal(SourceErrorCategory.QuerySyntax, ex.Category);
    }
}

public sealed class DatabaseQueryTests
{
    private static ColumnMapping Mapping(bool withId) => new(new Dictionary<string, string>
    {
        [ColumnMapping.Timestamp] = "CreatedAt",
        [ColumnMapping.Body] = "Message",
        [ColumnMapping.Severity] = "Level",
        [ColumnMapping.TraceId] = "TraceId",
        [ColumnMapping.RecordId] = withId ? "Id" : "",
    });

    private static DatabaseQueryRequest Request(LogQuery query, bool withId = true, DatabaseDialect? dialect = null) => new()
    {
        Dialect = dialect ?? SqlServerDialect.Instance,
        Source = "[dbo].[Logs]",
        Mapping = Mapping(withId),
        TextColumns = ["Message", "Level"],
        TimestampStorage = TimestampStorage.Utc,
        Query = query,
        Take = 100,
    };

    [Fact]
    public void Values_never_appear_in_sql_text()
    {
        var built = DatabaseQueryBuilder.Build(Request(new LogQuery { SearchText = "'; DROP TABLE Logs; --", CorrelationValue = "abc" }));

        Assert.DoesNotContain("DROP", built.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("abc", built.Sql, StringComparison.Ordinal);
        Assert.Contains(built.Parameters, p => p.Value is string s && s.Contains("drop table", StringComparison.Ordinal));
    }

    [Fact]
    public void Time_parameters_have_the_type_of_the_column()
    {
        var from = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(4));
        object Parameter(TimestampStorage storage, bool utc = true) => DatabaseQueryBuilder.Build(Request(new LogQuery { From = from }) with { TimestampStorage = storage, AssumeUtc = utc }).Parameters[0].Value;

        Assert.Equal(new DateTime(2026, 12, 1, 6, 0, 0), Assert.IsType<DateTime>(Parameter(TimestampStorage.Unzoned)));
        Assert.Equal(from.LocalDateTime, Assert.IsType<DateTime>(Parameter(TimestampStorage.Unzoned, utc: false)));
        Assert.Equal(DateTimeKind.Utc, Assert.IsType<DateTime>(Parameter(TimestampStorage.Utc)).Kind);
        Assert.IsType<DateTimeOffset>(Parameter(TimestampStorage.Offset));
    }

    [Fact]
    public void Keyset_cursor_continues_after_last_row()
    {
        var built = DatabaseQueryBuilder.Build(Request(new LogQuery()) with { After = new KeysetCursor(DateTime.UtcNow, 10L) });

        Assert.Contains("ORDER BY [CreatedAt] DESC, [Id] DESC", built.Sql, StringComparison.Ordinal);
        Assert.Contains("[CreatedAt] < @p0 OR ([CreatedAt] = @p0 AND [Id] < @p1)", built.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_id_column_falls_back_to_offset_paging()
    {
        var built = DatabaseQueryBuilder.Build(Request(new LogQuery(), withId: false) with { Skip = 200 });

        Assert.Contains("OFFSET", built.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(built.Parameters, p => p.Value is long l && l == 200);
    }

    [Fact]
    public void Severity_filter_matches_text_tokens()
    {
        var built = DatabaseQueryBuilder.Build(Request(new LogQuery { Severities = new HashSet<LogSeverity> { LogSeverity.Warning } }));

        Assert.Contains("LOWER(LTRIM(RTRIM(", built.Sql, StringComparison.Ordinal);
        Assert.Contains(built.Parameters, p => p.Value is string s && s == "warning");
    }

    [Fact]
    public void PostgreSql_uses_ilike_and_limit()
    {
        var request = Request(new LogQuery { SearchText = "timeout" }, dialect: PostgreSqlDialect.Instance) with { Source = "\"public\".\"logs\"" };

        var built = DatabaseQueryBuilder.Build(request);

        Assert.Contains("ILIKE", built.Sql, StringComparison.Ordinal);
        Assert.Contains("LIMIT", built.Sql, StringComparison.Ordinal);
        Assert.Contains("\"CreatedAt\"", built.Sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SELECT * FROM Logs WHERE Level = 'Error'")]
    [InlineData("WITH x AS (SELECT * FROM Logs ORDER BY Id OFFSET 0 ROWS) SELECT * FROM x")]
    [InlineData("SELECT * FROM Logs WHERE Message = 'please DELETE me; now' -- DROP TABLE")]
    [InlineData("SELECT \"update\" FROM Logs;")]
    public void Accepts_read_only_queries(string sql) =>
        Assert.Empty(ReadOnlySqlValidator.Validate(sql));

    [Theory]
    [InlineData("DELETE FROM Logs")]
    [InlineData("SELECT 1; DROP TABLE Logs")]
    [InlineData("SELECT * INTO Copy FROM Logs")]
    [InlineData("EXEC sp_who")]
    [InlineData("SELECT * FROM Logs ORDER BY CreatedAt")]
    [InlineData("")]
    public void Rejects_unsafe_or_unpageable_queries(string sql) =>
        Assert.NotEmpty(ReadOnlySqlValidator.Validate(sql));

    [Fact]
    public void Suggests_mapping_from_names_and_types()
    {
        var suggestions = ColumnMapping.Suggest([
            ("Id", "bigint"), ("CreatedAt", "datetime2"), ("Level", "nvarchar"), ("Message", "nvarchar"), ("TraceId", "varchar"), ("Extra", "nvarchar"),
        ]).ToDictionary(c => c.Name, c => c.SuggestedField);

        Assert.Equal(ColumnMapping.RecordId, suggestions["Id"]);
        Assert.Equal(ColumnMapping.Timestamp, suggestions["CreatedAt"]);
        Assert.Equal(ColumnMapping.Severity, suggestions["Level"]);
        Assert.Equal(ColumnMapping.Body, suggestions["Message"]);
        Assert.Equal(ColumnMapping.TraceId, suggestions["TraceId"]);
        Assert.Null(suggestions["Extra"]);
    }

    [Fact]
    public void Mapping_requires_timestamp_and_body_and_round_trips()
    {
        Assert.Equal(2, new ColumnMapping(new Dictionary<string, string>()).Validate().Count);

        var mapping = Mapping(withId: true);
        var parsed = ColumnMapping.Parse(mapping.Serialize());

        Assert.Empty(parsed.Validate());
        Assert.Equal("Id", parsed[ColumnMapping.RecordId]);
    }
}

public sealed class EventLogXPathBuilderTests
{
    [Fact]
    public void No_conditions_selects_everything() =>
        Assert.Equal("*", EventLogXPathBuilder.Build(new LogQuery(), new EventLogFilter()));

    [Fact]
    public void Combines_level_time_ids_and_provider()
    {
        var xpath = EventLogXPathBuilder.Build(
            new LogQuery
            {
                Severities = new HashSet<LogSeverity> { LogSeverity.Error },
                From = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            },
            new EventLogFilter { EventIds = [1000, 1001], Providers = ["Application Error"] });

        Assert.StartsWith("*[System[", xpath, StringComparison.Ordinal);
        Assert.Contains("Level=2", xpath, StringComparison.Ordinal);
        Assert.Contains("TimeCreated[@SystemTime>='2026-01-01T00:00:00", xpath, StringComparison.Ordinal);
        Assert.Contains("EventID=1000 or EventID=1001", xpath, StringComparison.Ordinal);
        Assert.Contains("Provider[@Name='Application Error']", xpath, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Service Control Manager", true)]
    [InlineData("x' or '1'='1", false)]
    [InlineData("a]b", false)]
    public void Rejects_literals_that_could_break_the_query(string value, bool safe) =>
        Assert.Equal(safe, EventLogXPathBuilder.IsSafeLiteral(value));
}

public sealed class DockerStreamTests
{
    private static byte[] Frame(byte stream, string payload)
    {
        var bytes = Encoding.UTF8.GetBytes(payload);
        var frame = new byte[8 + bytes.Length];
        frame[0] = stream;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), (uint)bytes.Length);
        bytes.CopyTo(frame, 8);
        return frame;
    }

    private static async Task<List<DockerLogLine>> ReadAll(byte[] data, bool tty)
    {
        var lines = new List<DockerLogLine>();
        await foreach (var line in DockerEngineClient.ReadStreamAsync(new MemoryStream(data), tty, CancellationToken.None))
        {
            lines.Add(line);
        }

        return lines;
    }

    [Fact]
    public async Task Demultiplexes_frames_and_joins_lines_split_across_frames()
    {
        var data = Frame(1, "2026-01-01T10:00:00.000000000Z hel")
            .Concat(Frame(2, "2026-01-01T10:00:01.000000000Z boom\n"))
            .Concat(Frame(1, "lo\r\n"))
            .ToArray();

        var lines = await ReadAll(data, tty: false);

        Assert.Equal(2, lines.Count);
        var stderr = Assert.Single(lines, l => l.Stream == DockerStream.Stderr);
        Assert.Equal("boom", stderr.Text);
        var stdout = Assert.Single(lines, l => l.Stream == DockerStream.Stdout);
        Assert.Equal("hello", stdout.Text);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero), stdout.Timestamp);
    }

    [Fact]
    public async Task Tty_stream_is_raw_text_with_trailing_partial_line()
    {
        var lines = await ReadAll(Encoding.UTF8.GetBytes("one\ntwo"), tty: true);

        Assert.Equal(["one", "two"], lines.Select(l => l.Text));
        Assert.All(lines, l => Assert.Null(l.Timestamp));
    }

    [Theory]
    [InlineData("npipe:////./pipe/docker_engine", true)]
    [InlineData("unix:///var/run/docker.sock", true)]
    [InlineData("tcp://10.0.0.5:2375", false)]
    [InlineData("", false)]
    public void Only_local_endpoints_are_allowed(string endpoint, bool ok) =>
        Assert.Equal(ok, DockerEngineClient.ValidateEndpoint(endpoint) is null);
}

public sealed class LokiConnectorTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(request), Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class StubProvider(HttpMessageHandler handler) : IHttpHandlerProvider
    {
        public HttpMessageHandler Get(bool allowInvalidCertificate) => handler;
    }

    private static string Streams(params (long Ns, string Line)[] values) =>
        new JsonObject
        {
            ["status"] = "success",
            ["data"] = new JsonObject
            {
                ["resultType"] = "streams",
                ["result"] = new JsonArray(new JsonObject
                {
                    ["stream"] = new JsonObject { ["service_name"] = "api", ["level"] = "error" },
                    ["values"] = new JsonArray(values.Select(v => (JsonNode)new JsonArray(v.Ns.ToString(), v.Line)).ToArray()),
                }),
            },
        }.ToJsonString();

    [Fact]
    public async Task Pages_backward_without_duplicates_and_rechecks_text_locally()
    {
        var call = 0;
        var handler = new StubHandler(_ => ++call switch
        {
            1 => Streams((3_000, "timeout three"), (2_000, "timeout two")),
            2 => Streams((2_000, "timeout two"), (1_000, "TIMEOUT one"), (1_000, "noise")),
            _ => Streams(),
        });
        var connector = new LokiLogConnector(Substitute.For<ISecretStore>(), new StubProvider(handler), TimeProvider.System, NullLogger<LokiLogConnector>.Instance);
        var config = LogSourceConfiguration.From(
            (HttpSourceSettings.BaseUrl, "http://localhost:3100"),
            (LokiSettings.Selector, "{app=\"api\"}"),
            (LokiSettings.PageSize, "2"));
        var query = new LogQuery
        {
            From = DateTimeOffset.UnixEpoch,
            To = DateTimeOffset.UnixEpoch.AddSeconds(1),
            SearchText = "timeout",
        };

        var entries = new List<LogEntry>();
        await foreach (var entry in connector.QueryAsync("src", config, query, CancellationToken.None))
        {
            entries.Add(entry);
        }

        Assert.Equal(["timeout three", "timeout two", "TIMEOUT one"], entries.Select(e => e.Body));
        Assert.Contains("direction=backward", handler.Requests[0], StringComparison.Ordinal);
        Assert.Contains("end=2001", handler.Requests[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(10)]
    public async Task More_lines_at_one_moment_than_a_page_holds_are_all_read(int pageSize)
    {
        // Ten lines share each time, as in a burst of logs.
        var stored = Enumerable.Range(0, 60).Select(i => (Ns: 1_000L + (i / 10), Line: $"line {i}")).ToArray();
        var entries = await ReadAsync(stored, pageSize);
        Assert.Equal(stored.Select(s => s.Line).Order(), entries.Select(e => e.Body).Order());
        Assert.Equal(entries.Select(e => e.RecordId).Order(), (await ReadAsync(stored, 1000)).Select(e => e.RecordId).Order());
        // Bookmarks keep the id, so it may not depend on the running process.
        Assert.Equal("loki:1005:fcd1e57586ebec39", entries.Single(e => e.Body == "line 59").RecordId);
    }

    [Fact]
    public async Task Too_many_lines_at_one_moment_are_an_error_and_not_a_short_result()
    {
        var stored = Enumerable.Range(0, 5_010).Select(i => (Ns: 2_000L, Line: $"line {i}")).Append((1_000L, "older")).ToArray();
        var error = await Assert.ThrowsAsync<LogSourceException>(() => ReadAsync(stored, 1000));
        Assert.Contains("narrower stream selector", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Answers like Loki: the newest lines before "end", at most "limit".</summary>
    private static async Task<List<LogEntry>> ReadAsync((long Ns, string Line)[] stored, int pageSize)
    {
        var handler = new StubHandler(request =>
        {
            var query = request.RequestUri!.Query.TrimStart('?').Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1]);
            return Streams(stored.Where(s => s.Ns < long.Parse(query["end"])).OrderByDescending(s => s.Ns).Take(int.Parse(query["limit"])).ToArray());
        });
        var connector = new LokiLogConnector(Substitute.For<ISecretStore>(), new StubProvider(handler), TimeProvider.System, NullLogger<LokiLogConnector>.Instance);
        var config = LogSourceConfiguration.From((HttpSourceSettings.BaseUrl, "http://localhost:3100"), (LokiSettings.Selector, "{app=\"api\"}"), (LokiSettings.PageSize, pageSize.ToString()));
        return await connector.QueryAsync("src", config, new LogQuery { From = DateTimeOffset.UnixEpoch, To = DateTimeOffset.UnixEpoch.AddSeconds(1), MaxResults = 100_000 }, CancellationToken.None).ToListAsync();
    }

    [Fact]
    public async Task Redirects_are_not_followed()
    {
        var port = FreePort();
        using var server = new HttpListener { Prefixes = { $"http://localhost:{port}/" } };
        server.Start();
        var requests = 0;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var context = await server.GetContextAsync();
                requests++;
                context.Response.Redirect($"http://localhost:{port}/elsewhere");
                context.Response.Close();
            }
        });
        using var handlers = new DefaultHttpHandlerProvider();
        var connector = new LokiLogConnector(Substitute.For<ISecretStore>(), handlers, TimeProvider.System, NullLogger<LokiLogConnector>.Instance);
        var config = LogSourceConfiguration.From((HttpSourceSettings.BaseUrl, $"http://localhost:{port}"), (LokiSettings.Selector, "{app=\"api\"}"));

        var error = await Assert.ThrowsAsync<LogSourceException>(async () =>
        {
            await foreach (var _ in connector.QueryAsync("src", config, new LogQuery(), CancellationToken.None))
            {
            }
        });

        Assert.Equal(SourceErrorCategory.Configuration, error.Category);
        Assert.Contains("/elsewhere", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, requests);
    }

    private static int FreePort()
    {
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
