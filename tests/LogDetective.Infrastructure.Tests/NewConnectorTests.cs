using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Fields;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Kubernetes;
using LogDetective.Infrastructure.OpenTelemetry;
using LogDetective.Infrastructure.Remote;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LogDetective.Infrastructure.Tests;

public class W3cParserTests
{
    private static readonly string[] Lines =
    [
        "#Software: Microsoft Internet Information Services 10.0", "#Date: 2026-12-01 10:00:00",
        "#Fields: date time s-sitename cs-method cs-uri-stem cs-uri-query sc-status time-taken cs(User-Agent)",
        "2026-12-01 10:00:01 W3SVC1 GET /orders id=7 200 15 curl/8.0", "2026-12-01 10:00:02 W3SVC1 POST /orders - 500 1200 -",
        "#Fields: time cs-method cs-uri-stem sc-status", "10:00:03 GET /health 404", "10:00:04 GET /too many values here",
    ];

    private static readonly ParseContext Context = new() { SourceId = "s", InputIndex = 0, InputName = "u_ex.log", Resource = LogEntry.EmptyFields, AssumeUtcForUnzoned = false };

    private static List<LogEntry> Parse(IEnumerable<string> lines, W3cParser? parser = null)
    {
        parser ??= new W3cParser();
        return lines.Select((l, i) =>
        {
            var record = new RawRecord(i + 1);
            record.Add(l, 1, 10_000);
            return parser.Parse(record, Context);
        }).OfType<LogEntry>().ToList();
    }

    [Fact]
    public void Columns_status_and_duration_are_read()
    {
        var entries = Parse(Lines);
        Assert.Equal(4, entries.Count);
        Assert.Equal(("GET /orders 200", "W3SVC1", LogSeverity.Information), (entries[0].Body, entries[0].ServiceName, entries[0].Severity));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 1, TimeSpan.Zero), entries[0].Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(1200), SpanTiming.TryRead(entries[1])!.Value.Duration);
        Assert.Equal(LogSeverity.Error, entries[1].Severity);
        Assert.False(entries[1].Attributes.ContainsKey("cs-uri-query"));
        Assert.All(entries.Take(3), e => Assert.Null(e.ParseDiagnostic));
    }

    [Fact]
    public void Field_list_can_change_and_the_date_comes_from_the_directive()
    {
        var entries = Parse(Lines);
        Assert.Equal((LogSeverity.Warning, new DateTimeOffset(2026, 12, 1, 10, 0, 3, TimeSpan.Zero)), (entries[2].Severity, entries[2].Timestamp!.Value));
        Assert.Contains("Expected 4 fields", entries[3].ParseDiagnostic);
    }

    [Fact]
    public void Reading_can_start_in_the_middle()
    {
        Assert.NotNull(Parse([Lines[3]])[0].ParseDiagnostic);
        var parser = new W3cParser();
        parser.ReadHeader(Lines[..3]);
        Assert.Equal("GET /orders 200", Parse([Lines[3]], parser)[0].Body);

        var csv = new CsvParser();
        csv.ReadHeader(["time,level,message", "2026-12-01T10:00:00Z,Error,first"]);
        var record = new RawRecord(9);
        record.Add("2026-12-01T10:00:05Z,Error,later", 1, 1000);
        Assert.Equal("later", csv.Parse(record, Context)!.Body);
    }

    [Fact]
    public void Format_is_detected() => Assert.Equal(W3cParser.ParserId, FormatDetector.Detect(Lines, "u_ex261201.log").ParserId);
}

public class KubernetesConnectorTests
{
    private const string Pods = """
        {"metadata":{},"items":[
          {"metadata":{"name":"orders-1","labels":{"app":"orders"}},"spec":{"nodeName":"n1","containers":[{"name":"api"},{"name":"proxy"}]},
           "status":{"containerStatuses":[{"name":"api","restartCount":2},{"name":"proxy","restartCount":0}]}}]}
        """;

    private sealed class Api(Func<string, (HttpStatusCode, string)> respond) : HttpMessageHandler, IHttpHandlerProvider
    {
        public List<string> Requests { get; } = [];

        public HttpMessageHandler Get(bool allowInvalidCertificate) => this;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            lock (Requests)
            {
                Requests.Add(request.RequestUri!.PathAndQuery);
            }

            var (status, body) = respond(request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) });
        }
    }

    private static KubernetesLogConnector Connector(Api api) => new(Substitute.For<ISecretStore>(), api, TimeProvider.System, NullLogger<KubernetesLogConnector>.Instance);

    private static LogSourceConfiguration Configuration(KubernetesLogConnector connector) => connector.CreateDefaultConfiguration().With(KubernetesSettings.Selector, "app=orders");

    private static (HttpStatusCode, string) Respond(string url) => (HttpStatusCode.OK, !url.Contains("/log?") ? Pods
        : url.Contains("container=proxy") ? "2026-12-01T10:00:03.5Z GET / 200\n"
        : url.Contains("previous=true") ? "2026-12-01T09:59:00Z ERROR crashed\n2026-12-01T09:59:00Z    at App.Main()\n"
        : "2026-12-01T10:00:00.123456789Z {\"level\":\"error\",\"message\":\"boom\",\"traceId\":\"0af7651916cd43dd8448eb211c80319c\"}\n2026-12-01T10:05:00Z too late\n");

    [Fact]
    public async Task Reads_all_containers_and_the_previous_run_of_restarted_ones()
    {
        var api = new Api(Respond);
        var connector = Connector(api);
        var from = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var entries = await connector.QueryAsync("k", Configuration(connector), new LogQuery { From = from, To = from.AddMinutes(61) }, CancellationToken.None).ToListAsync();
        Assert.Equal(3, entries.Count);
        Assert.Contains("App.Main", entries[0].RawRecord);
        Assert.Equal(("boom", "orders", "n1", LogSeverity.Error), (entries[1].Body, entries[1].ServiceName, entries[1].HostName, entries[1].Severity));
        Assert.Equal("orders-1", entries[1].Resource["k8s.pod.name"]);
        Assert.Equal(3, entries.Select(e => e.RecordId).Distinct().Count());
        Assert.Contains("labelSelector=app%3Dorders", api.Requests[0]);
        Assert.Contains(api.Requests, r => r.Contains("sinceTime=2026-12-01T09%3A00%3A00Z") && r.Contains("timestamps=true"));
    }

    [Fact]
    public async Task Missing_permission_and_wrong_server_are_explained()
    {
        var connector = Connector(new Api(_ => (HttpStatusCode.Forbidden, "pods is forbidden")));
        Assert.Contains("not allowed", (await connector.TestConnectionAsync(Configuration(connector), default)).Message);
        connector = Connector(new Api(_ => (HttpStatusCode.OK, "<html>")));
        Assert.Contains("not from a Kubernetes API server", (await connector.TestConnectionAsync(Configuration(connector), default)).Message);
    }

    [Fact]
    public async Task One_failing_container_does_not_end_the_live_view()
    {
        var connector = Connector(new Api(url => url.Contains("container=api") ? (HttpStatusCode.BadRequest, "container is waiting to start") : Respond(url)));
        var events = await connector.TailAsync("k", Configuration(connector), new TailOptions(), CancellationToken.None).ToListAsync();
        Assert.Contains(events, e => e is TailRecord { Entry.Body: "GET / 200" });
        Assert.Contains(events, e => e is TailNotice n && n.Message.Contains("waiting to start"));
    }

    [Fact]
    public async Task Names_can_be_browsed()
    {
        var connector = Connector(new Api(url => (HttpStatusCode.OK, url.Contains("/pods") ? Pods : """{"items":[{"metadata":{"name":"shop"}},{"metadata":{"name":"default"}}]}""")));
        Assert.Equal(["default", "shop"], (await connector.DiscoverAsync(KubernetesSettings.Namespace, Configuration(connector), default)).Select(o => o.Value));
        Assert.Equal("orders-1", Assert.Single(await connector.DiscoverAsync(KubernetesSettings.Pods, Configuration(connector), default)).Value);
    }
}

public sealed class OtlpTests : IDisposable
{
    private const string Trace = """
        {"resourceSpans":[{"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"orders"}}]},"scopeSpans":[{"scope":{"name":"http"},"spans":[
          {"traceId":"0AF7651916CD43DD8448EB211C80319C","spanId":"b7ad6b7169203331","parentSpanId":"00f067aa0ba902b7","name":"POST /orders","kind":2,
           "startTimeUnixNano":"1796119200000000000","endTimeUnixNano":"1796119200250000000","attributes":[{"key":"http.status","value":{"intValue":"500"}}],"status":{"code":2,"message":"failed"},
           "events":[{"timeUnixNano":"1796119200100000000","name":"exception","attributes":[{"key":"exception.type","value":{"stringValue":"System.TimeoutException"}},{"key":"exception.message","value":{"stringValue":"too slow"}}]}]}]}]}]}
        """;

    private const string Logs = """
        {"resourceLogs":[{"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"pay"}}]},"scopeLogs":[{"logRecords":[
          {"timeUnixNano":"1796119200000000000","severityNumber":17,"severityText":"ERR","body":{"stringValue":"declined"},"traceId":"0af7651916cd43dd8448eb211c80319c","spanId":"0000000000000000",
           "attributes":[{"key":"tags","value":{"arrayValue":{"values":[{"stringValue":"a"},{"boolValue":true}]}}}]},
          {"severityNumber":9,"body":{"kvlistValue":{"values":[{"key":"order","value":{"intValue":7}}]}}}]}]}]}
        """;

    private readonly string _directory = Directory.CreateTempSubdirectory("otlp").FullName;
    private readonly OtlpLogConnector _connector = new(TimeProvider.System);

    public void Dispose() => Directory.Delete(_directory, true);

    private async Task<List<LogEntry>> ReadAsync(string content)
    {
        var path = Path.Combine(_directory, "otlp.json");
        await File.WriteAllTextAsync(path, content);
        return await _connector.QueryAsync("o", LogSourceConfiguration.From((FileSourceSettings.Paths, path)), new LogQuery(), CancellationToken.None).ToListAsync();
    }

    private static string OneLine(string json) => json.ReplaceLineEndings(string.Empty);

    [Fact]
    public async Task Spans_logs_and_events_become_records()
    {
        var entries = await ReadAsync(OneLine(Trace) + "\n" + OneLine(Logs) + "\n{\"resourceMetrics\":[]}\n{broken\n");
        Assert.Equal(5, entries.Count);
        var span = entries[0];
        Assert.Equal(("POST /orders", "orders", LogSeverity.Error, "0af7651916cd43dd8448eb211c80319c"), (span.Body, span.ServiceName, span.Severity, span.TraceId));
        Assert.Equal(TimeSpan.FromMilliseconds(250), SpanTiming.TryRead(span)!.Value.Duration);
        Assert.Equal("00f067aa0ba902b7", FieldResolver.ParentSpanId(span));
        Assert.Equal(500L, span.Attributes["http.status"]);
        Assert.Equal(("too slow", "System.TimeoutException", span.SpanId), (entries[1].Body, entries[1].ExceptionType, entries[1].SpanId));
        Assert.Equal(("declined", LogSeverity.Error), (entries[2].Body, entries[2].Severity));
        Assert.Null(entries[2].SpanId);
        Assert.Equal(["a", true], Assert.IsAssignableFrom<IEnumerable<object?>>(entries[2].Attributes["tags"]));
        Assert.Equal(7L, entries[3].Attributes["order"]);
        Assert.NotNull(entries[3].ParseDiagnostic);
        Assert.Contains("cannot be read", entries[4].ParseDiagnostic);
        Assert.Equal(5, entries.Select(e => e.RecordId).Distinct().Count());
    }

    [Fact]
    public async Task Formatted_document_is_read_as_one_message() =>
        Assert.Equal(2, (await ReadAsync(JsonSerializer.Serialize(JsonDocument.Parse(Trace), new JsonSerializerOptions { WriteIndented = true }))).Count);

    private static byte[] Message(params (int Number, object Value)[] fields)
    {
        var bytes = new List<byte>();
        foreach (var (number, value) in fields)
        {
            var data = value switch { string s => Encoding.UTF8.GetBytes(s), byte[] b => b, _ => null };
            Varint((ulong)(number << 3 | (data is not null ? 2 : value is ulong ? 1 : 0)));
            if (data is not null)
            {
                Varint((ulong)data.Length);
                bytes.AddRange(data);
            }
            else if (value is ulong fixed64)
            {
                bytes.AddRange(BitConverter.GetBytes(fixed64));
            }
            else
            {
                Varint((ulong)(int)value);
            }
        }

        return [.. bytes];

        void Varint(ulong value)
        {
            for (; value >= 0x80; value >>= 7)
            {
                bytes.Add((byte)(value | 0x80));
            }

            bytes.Add((byte)value);
        }
    }

    private static byte[] ProtobufLogs()
    {
        var service = Message((1, "service.name"), (2, Message((1, "pay"))));
        var record = Message((1, 1796119200000000000UL), (2, 17), (5, Message((1, "ödəniş"))), (6, Message((1, "n"), (2, Message((3, 300))))), (9, Convert.FromHexString("0af7651916cd43dd8448eb211c80319c")), (99, "unknown"));
        var scope = Message((2, record), (2, record));
        return Message((1, Message((1, Message((1, service))), (2, scope))));
    }

    [Fact]
    public void Protobuf_gives_the_same_records()
    {
        using var document = JsonDocument.Parse(OtlpProtobuf.ReadLogs(ProtobufLogs()).ToJsonString());
        var entries = OtlpReader.Read(document.RootElement, "o", "x", new Dictionary<string, object?>(), DateTimeOffset.UtcNow).ToList();
        Assert.Equal(2, entries.Count);
        Assert.Equal(("ödəniş", "pay", LogSeverity.Error, 300L), (entries[0].Body, entries[0].ServiceName, entries[0].Severity, entries[0].Attributes["n"]));
        Assert.Equal("0af7651916cd43dd8448eb211c80319c", entries[0].TraceId);
    }

    [Fact]
    public void Damaged_protobuf_is_rejected()
    {
        var valid = ProtobufLogs();
        foreach (var length in Enumerable.Range(1, valid.Length - 1))
        {
            try
            {
                OtlpProtobuf.ReadLogs(valid.AsSpan(0, length));
            }
            catch (InvalidDataException)
            {
                // The only exception that is allowed.
            }
        }

        var random = new Random(1);
        for (var i = 0; i < 2000; i++)
        {
            var noise = new byte[random.Next(1, 80)];
            random.NextBytes(noise);
            try
            {
                OtlpProtobuf.ReadTraces(noise);
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    [Fact]
    public async Task Live_data_is_received_and_web_pages_are_refused()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var configuration = LogSourceConfiguration.From((OtlpSettings.Port, port.ToString()));
        await using var events = _connector.TailAsync("o", configuration, new TailOptions(), stop.Token).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        Assert.IsType<TailNotice>(events.Current);
        var next = events.MoveNextAsync().AsTask();

        using var client = new HttpClient { BaseAddress = new Uri($"http://localhost:{port}/") };
        async Task<HttpStatusCode> PostAsync(string path, byte[] body, string type, string? origin = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new(type);
            if (origin is not null)
            {
                request.Headers.Add("Origin", origin);
            }

            using var response = await client.SendAsync(request, stop.Token);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync("v1/logs", ProtobufLogs(), "application/x-protobuf", "https://evil.example"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, await PostAsync("v1/logs", ProtobufLogs(), "text/plain"));
        Assert.Equal(HttpStatusCode.NotFound, await PostAsync("other", ProtobufLogs(), "application/x-protobuf"));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync("v1/logs", [0xFF, 0xFF], "application/x-protobuf"));
        Assert.Equal(HttpStatusCode.OK, await PostAsync("v1/logs", ProtobufLogs(), "application/x-protobuf"));
        Assert.True(await next);
        Assert.Equal("ödəniş", Assert.IsType<TailRecord>(events.Current).Entry.Body);
        Assert.Equal(HttpStatusCode.OK, await PostAsync("v1/traces", Encoding.UTF8.GetBytes(Trace), "application/json"));

        // The port is taken; a second view says so instead of failing silently.
        await Assert.ThrowsAsync<LogSourceException>(async () => await _connector.TailAsync("p", configuration, new TailOptions(), stop.Token).FirstAsync(stop.Token));
    }
}
