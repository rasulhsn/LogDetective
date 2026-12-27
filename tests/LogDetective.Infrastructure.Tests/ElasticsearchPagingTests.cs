using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Elasticsearch;
using LogDetective.Infrastructure.Remote;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LogDetective.Infrastructure.Tests;

/// <summary>Paging on servers without the point-in-time of Elasticsearch, such as OpenSearch.</summary>
public sealed class ElasticsearchPagingTests
{
    /// <summary>Refuses a point-in-time and answers searches like the server: newest first, after "search_after", at most "size".</summary>
    private sealed class Server((object Time, string Message)[] documents) : HttpMessageHandler, IHttpHandlerProvider
    {
        public HttpMessageHandler Get(bool allowInvalidCertificate) => this;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("_pit", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":"no handler found"}""") };
            }

            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            var after = (long?)body["search_after"]?[0] ?? long.MaxValue;
            var hits = documents.Select((d, i) => (d.Time, d.Message, Id: i)).Where(d => d.Time is not long t || t < after).OrderByDescending(d => d.Time).Take((int)body["size"]!)
                .Select(d => (JsonNode)new JsonObject
                {
                    ["_index"] = "logs", ["_id"] = d.Id.ToString(), ["_source"] = new JsonObject { ["message"] = d.Message }, ["sort"] = new JsonArray(JsonValue.Create(d.Time)),
                });
            var answer = new JsonObject { ["hits"] = new JsonObject { ["hits"] = new JsonArray(hits.ToArray()) } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }

    private static async Task<List<LogEntry>> ReadAsync((object, string)[] documents, int pageSize)
    {
        var connector = new ElasticsearchLogConnector(Substitute.For<ISecretStore>(), new Server(documents), TimeProvider.System, NullLogger<ElasticsearchLogConnector>.Instance);
        var config = LogSourceConfiguration.From((HttpSourceSettings.BaseUrl, "http://localhost:9200"), (ElasticsearchSettings.Index, "logs"), (ElasticsearchSettings.PageSize, pageSize.ToString()));
        return await connector.QueryAsync("src", config, new LogQuery { MaxResults = 100_000 }, CancellationToken.None).ToListAsync();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(10)]
    public async Task More_documents_at_one_moment_than_a_page_holds_are_all_read(int pageSize)
    {
        // Ten documents share each time, as in a burst of logs.
        var documents = Enumerable.Range(0, 60).Select(i => ((object)(1_000L + (i / 10)), $"line {i}")).ToArray();
        var entries = await ReadAsync(documents, pageSize);
        Assert.Equal(documents.Select(d => d.Item2).Order(), entries.Select(e => e.Body).Order());
    }

    [Fact]
    public async Task Documents_that_cannot_be_reached_are_an_error_and_not_a_short_result()
    {
        var burst = Enumerable.Range(0, 10_010).Select(i => ((object)2_000L, $"line {i}")).Append((1_000L, "older")).ToArray();
        Assert.Contains("same time", (await Assert.ThrowsAsync<LogSourceException>(() => ReadAsync(burst, 5_000))).Message, StringComparison.Ordinal);

        var text = Enumerable.Range(0, 20).Select(i => ((object)$"day {i:00}", $"line {i}")).ToArray();
        Assert.Contains("not a date field", (await Assert.ThrowsAsync<LogSourceException>(() => ReadAsync(text, 10))).Message, StringComparison.Ordinal);
    }
}
