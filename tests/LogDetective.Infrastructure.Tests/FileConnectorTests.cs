using System.IO.Compression;
using System.Text;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Files;
using LogDetective.Infrastructure.Files.Indexing;
using LogDetective.Infrastructure.Files.Parsing;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogDetective.Infrastructure.Tests;

public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "logdetective-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name, string content, Encoding? encoding = null)
    {
        var path = System.IO.Path.Combine(Path, name);
        System.IO.File.WriteAllText(path, content, encoding ?? new UTF8Encoding(false));
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public class FileConnectorTests : IDisposable
{
    private readonly TempDir _dir = new();
    private static readonly FileConnectorOptions Settings = new() { AssumeUtcForUnzoned = true };
    private readonly FileLogConnector _connector = new(Settings, new ParserFactory([new BuiltInParserProvider()]), new FileIndexStore((string?)null, Settings), TimeProvider.System, NullLogger<FileLogConnector>.Instance);

    public void Dispose() => _dir.Dispose();

    private static LogSourceConfiguration Config(params string[] paths) =>
        LogSourceConfiguration.From((FileSourceSettings.Paths, FileSourceSettings.JoinPaths(paths)));

    private async Task<List<LogEntry>> ReadAll(LogSourceConfiguration config)
    {
        var list = new List<LogEntry>();
        await foreach (var e in _connector.QueryAsync("src", config, new LogQuery(), CancellationToken.None))
        {
            list.Add(e);
        }

        return list;
    }

    [Fact]
    public async Task Parses_dotnet_log_with_multiline_exception()
    {
        var path = _dir.File("app.log", """
            2026-12-04 10:00:00.123 +00:00 [INF] Application started CorrelationId=abc-1
            2026-12-04 10:00:01.000 +00:00 [ERR] Payment failed for order 42
            System.InvalidOperationException: Card declined
               at Payments.Service.Charge(Order order) in C:\src\Payments\Service.cs:line 42
               at Payments.Api.Post() in C:\src\Payments\Api.cs:line 10
            2026-12-04 10:00:02.000 +00:00 [WRN] Retrying
            """);

        var entries = await ReadAll(Config(path));

        Assert.Equal(3, entries.Count);
        Assert.Equal(LogSeverity.Information, entries[0].Severity);
        Assert.Equal("INF", entries[0].SeverityText);
        Assert.Equal("abc-1", entries[0].CorrelationId);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 10, 0, 0, 123, TimeSpan.Zero), entries[0].Timestamp);

        var error = entries[1];
        Assert.Equal(LogSeverity.Error, error.Severity);
        Assert.Equal("System.InvalidOperationException", error.ExceptionType);
        Assert.Equal("Card declined", error.ExceptionMessage);
        Assert.Contains("Payments.Api.Post", error.StackTrace);
        Assert.StartsWith("Payment failed", error.Body);
        Assert.Contains("Card declined", error.RawRecord);
        Assert.Equal(LogSeverity.Warning, entries[2].Severity);
    }

    [Fact]
    public async Task Parses_java_and_python_traces()
    {
        var path = _dir.File("mixed.log", """
            2026-12-04 10:00:00,500 ERROR [main] c.e.OrderService - Lookup failed
            java.lang.NullPointerException: order is null
            	at com.example.OrderService.find(OrderService.java:42)
            Caused by: java.io.IOException: socket closed
            	at com.example.Db.read(Db.java:7)
            2026-12-04 10:00:01,000 ERROR worker crashed
            Traceback (most recent call last):
              File "worker.py", line 10, in <module>
                run()
            ValueError: bad input
            """);

        var entries = await ReadAll(Config(path));

        Assert.Equal(2, entries.Count);
        Assert.Equal("java.lang.NullPointerException", entries[0].ExceptionType);
        Assert.Contains("Caused by", entries[0].StackTrace);
        Assert.Equal(500, entries[0].Timestamp!.Value.Millisecond);
        Assert.Equal("ValueError", entries[1].ExceptionType);
        Assert.Equal("bad input", entries[1].ExceptionMessage);
    }

    [Theory]
    [InlineData("2026-12-04 10:00:00,500 [main] WARN  c.e.OrderService - Stock is low", "WARN", "main", "c.e.OrderService", "Stock is low")]
    [InlineData("2026-12-04 10:00:00.500 [http-nio-1] INFO started", "INFO", "http-nio-1", null, "started")]
    [InlineData("2026-12-04 10:00:00.500 ERROR [http-nio-1] c.e.OrderService : Lookup failed", "ERROR", "http-nio-1", "c.e.OrderService", "Lookup failed")]
    [InlineData("2026-12-04T10:00:00.500Z  INFO 4711 --- [shop] [           main] c.e.OrderService : Ready", "INFO", "main", "c.e.OrderService", "Ready")]
    [InlineData("2026-12-04T10:00:00.500Z  INFO 4711 --- [main] o.s.b.w.e.tomcat.TomcatWebServer  : Tomcat started", "INFO", "main", "o.s.b.w.e.tomcat.TomcatWebServer", "Tomcat started")]
    [InlineData("2026-12-04 10:00:00.500 info: Shop.Orders[17] Order accepted", "info", null, "Shop.Orders", "Order accepted")]
    [InlineData("2026-12-04 10:00:00.500 [info] [cache] - miss", "info", null, null, "[cache] - miss")]
    public async Task Reads_level_thread_and_logger_of_usual_layouts(string line, string level, string? thread, string? logger, string body)
    {
        var entry = Assert.Single(await ReadAll(Config(_dir.File("app.log", line + "\n"))));

        Assert.Equal(level, entry.SeverityText);
        Assert.Equal(body, entry.Body);
        Assert.Equal(line, entry.RawRecord);
        Assert.Equal(thread, entry.Attributes.GetValueOrDefault("thread"));
        Assert.Equal(logger, entry.Attributes.GetValueOrDefault("logger"));
        Assert.NotNull(entry.Timestamp);
    }

    [Fact]
    public async Task Reads_the_message_of_the_dotnet_console_format()
    {
        var entries = await ReadAll(Config(_dir.File("console.log", """
            info: Microsoft.Hosting.Lifetime[14]
                  Now listening on: http://localhost:5000
            fail: Shop.Orders[0]
                  Order 7 could not be stored
                  System.TimeoutException: Too slow
                     at Shop.Orders.Store() in Orders.cs:line 3
            """)));

        Assert.Equal(["Now listening on: http://localhost:5000", "Order 7 could not be stored"], entries.Select(e => e.Body));
        Assert.Equal(["Microsoft.Hosting.Lifetime", "Shop.Orders"], entries.Select(e => e.Attributes["logger"]));
        Assert.Equal("14", entries[0].Attributes["event_id"]);
        Assert.False(entries[1].Attributes.ContainsKey("event_id"));
        Assert.Equal((LogSeverity.Error, "System.TimeoutException", "Too slow"), (entries[1].Severity, entries[1].ExceptionType, entries[1].ExceptionMessage));
    }

    [Fact]
    public async Task Export_of_OpenTelemetry_is_not_taken_for_a_record()
    {
        var entry = Assert.Single(await ReadAll(Config(_dir.File("otel.json", """{"resourceLogs":[{"scopeLogs":[{"logRecords":[{"body":{"stringValue":"x"}}]}]}]}""" + "\n"))));
        Assert.Equal(ParseProblem.OtherFormat, entry.ParseProblem);
        Assert.Contains("OpenTelemetry (OTLP)", entry.ParseDiagnostic);
    }

    [Fact]
    public async Task Parses_serilog_clef_and_keeps_malformed_lines()
    {
        var path = _dir.File("app.clef", """
            {"@t":"2026-12-04T10:00:00.0000000Z","@mt":"Order {OrderId} placed","OrderId":17,"CorrelationId":"c-1","Application":"shop"}
            {"@t":"2026-12-04T10:00:01Z","@l":"Error","@m":"Boom","@x":"System.Exception: Boom\n   at A.B()","@tr":"4bf92f3577b34da6a3ce929d0e0e4736"}
            {this is not json
            """);

        var entries = await ReadAll(Config(path));

        Assert.Equal(3, entries.Count);
        Assert.Equal("Order 17 placed", entries[0].Body);
        Assert.Equal(LogSeverity.Information, entries[0].Severity); // CLEF: missing @l means Information
        Assert.Equal("c-1", entries[0].CorrelationId);
        Assert.Equal("shop", entries[0].ServiceName);
        Assert.Equal(17L, entries[0].Attributes["OrderId"]);

        Assert.Equal(LogSeverity.Error, entries[1].Severity);
        Assert.Equal("System.Exception", entries[1].ExceptionType);
        Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", entries[1].TraceId);

        Assert.True(entries[2].IsMalformed);
        Assert.Equal("{this is not json", entries[2].RawRecord);
    }

    [Fact]
    public async Task Parses_ecs_style_nested_json()
    {
        var path = _dir.File("ecs.jsonl", """
            {"@timestamp":"2026-12-04T10:00:00Z","log":{"level":"warn"},"message":"slow","service":{"name":"api"},"trace":{"id":"t1"},"http":{"status":500}}
            """);

        var entry = Assert.Single(await ReadAll(Config(path)));

        Assert.Equal(LogSeverity.Warning, entry.Severity);
        Assert.Equal("api", entry.ServiceName);
        Assert.Equal("t1", entry.TraceId);
        Assert.Equal("slow", entry.Body);
        Assert.True(entry.Attributes.ContainsKey("http"));
    }

    [Fact]
    public async Task Parses_json_array_files()
    {
        var path = _dir.File("export.json", """[{"timestamp":"2026-12-04T10:00:00Z","level":"error","msg":"a"},{"level":"info","msg":"b"}]""");

        var entries = await ReadAll(Config(path));

        Assert.Equal(["a", "b"], entries.Select(e => e.Body));
        Assert.Null(entries[1].Timestamp); // never invented
    }

    [Fact]
    public async Task Parses_csv_with_quoted_multiline_fields()
    {
        var path = _dir.File("logs.csv", "CreatedAt,Severity,Message,CorrelationId,UserId\n" +
                                         "2026-12-04T10:00:00Z,Error,\"Line one\nline two, with comma\",c-7,u1\n" +
                                         "2026-12-04T10:00:05Z,Information,Plain,c-8,u2\n");

        var entries = await ReadAll(Config(path));

        Assert.Equal(2, entries.Count);
        Assert.Equal("Line one\nline two, with comma", entries[0].Body);
        Assert.Equal(LogSeverity.Error, entries[0].Severity);
        Assert.Equal("c-7", entries[0].CorrelationId);
        Assert.Equal("u1", entries[0].Attributes["UserId"]);
    }

    [Fact]
    public async Task Reads_gzip_and_zip_archives()
    {
        var gzPath = System.IO.Path.Combine(_dir.Path, "old.log.gz");
        await using (var gz = new GZipStream(File.Create(gzPath), CompressionLevel.Fastest))
        {
            await gz.WriteAsync(Encoding.UTF8.GetBytes("2026-12-04 09:00:00Z [INF] from gzip\n"));
        }

        var zipPath = System.IO.Path.Combine(_dir.Path, "bundle.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            await using var writer = new StreamWriter(zip.CreateEntry("svc/app.log").Open());
            await writer.WriteAsync("2026-12-04 09:00:01Z [ERR] from zip\n");
        }

        var entries = await ReadAll(Config(gzPath, zipPath));

        Assert.Equal(["from gzip", "from zip"], entries.Select(e => e.Body));
        Assert.Equal("bundle.zip!svc/app.log", entries[1].Resource["log.file.name"]);
    }

    [Fact]
    public async Task Rotation_sets_are_read_oldest_first()
    {
        _dir.File("app.log.2", "2026-12-04 08:00:00Z [INF] two\n");
        _dir.File("app.log.1", "2026-12-04 09:00:00Z [INF] one\n");
        var active = _dir.File("app.log", "2026-12-04 10:00:00Z [INF] active\n");

        var config = Config(active).With(FileSourceSettings.IncludeRotated, "true");
        var entries = await ReadAll(config);

        Assert.Equal(["two", "one", "active"], entries.Select(e => e.Body));
    }

    [Fact]
    public async Task Detects_utf16_and_windows1252()
    {
        var utf16 = _dir.File("u16.log", "2026-12-04 10:00:00Z [INF] Привет\n", new UnicodeEncoding(false, true));
        var latin = System.IO.Path.Combine(_dir.Path, "cp1252.log");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        await File.WriteAllBytesAsync(latin, Encoding.GetEncoding(1252).GetBytes("2026-12-04 10:00:00Z [INF] café crème\n"));

        Assert.Equal("Привет", Assert.Single(await ReadAll(Config(utf16))).Body);
        Assert.Equal("café crème", Assert.Single(await ReadAll(Config(latin))).Body);

        var metadata = await _connector.GetMetadataAsync(Config(latin), CancellationToken.None);
        Assert.Equal("Windows-1252", metadata.Properties["encoding"], ignoreCase: true);
        Assert.Equal("Low", metadata.Properties["encodingConfidence"]);
    }

    [Fact]
    public async Task Unstructured_text_is_line_per_record_with_low_confidence()
    {
        var path = _dir.File("notes.txt", "first thing happened\nsecond thing happened\n    indented detail\nthird\n");

        var entries = await ReadAll(Config(path));
        var metadata = await _connector.GetMetadataAsync(Config(path), CancellationToken.None);

        Assert.Equal(3, entries.Count);
        Assert.Contains("indented detail", entries[1].RawRecord);
        Assert.All(entries, e => Assert.Null(e.Timestamp));
        Assert.Equal("False", metadata.Properties["parserConfident"]);
    }

    [Fact]
    public async Task Large_file_is_streamed_and_cancellable()
    {
        var path = System.IO.Path.Combine(_dir.Path, "big.log");
        await using (var writer = new StreamWriter(path))
        {
            for (var i = 0; i < 200_000; i++)
            {
                await writer.WriteLineAsync($"2026-12-04 10:00:00Z [INF] record number {i}");
            }
        }

        using var cts = new CancellationTokenSource();
        var count = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in _connector.QueryAsync("src", Config(path), new LogQuery(), cts.Token))
            {
                if (++count == 1000)
                {
                    await cts.CancelAsync();
                }
            }
        });

        Assert.Equal(1000, count);
    }

    [Fact]
    public void Validation_reports_missing_paths_and_bad_patterns()
    {
        var config = Config(System.IO.Path.Combine(_dir.Path, "missing.log"))
            .With(FileSourceSettings.RecordStartPattern, "([");

        var errors = _connector.ValidateConfiguration(config);

        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public async Task Tail_follows_appended_lines_and_reports_truncation()
    {
        var path = _dir.File("live.log", "2026-12-04 10:00:00Z [INF] existing\n");
        var options = new TailOptions { InitialLines = 1, PollInterval = TimeSpan.FromMilliseconds(50) };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var events = new List<TailEvent>();

        var tail = Task.Run(async () =>
        {
            await foreach (var e in _connector.TailAsync("src", Config(path), options, cts.Token))
            {
                events.Add(e);
                if (events.OfType<TailRecord>().Any(r => r.Entry.Body == "after truncate"))
                {
                    break;
                }
            }
        });

        await WaitUntil(() => events.OfType<TailRecord>().Any(r => r.Entry.Body == "existing"));
        await File.AppendAllTextAsync(path, "2026-12-04 10:00:01Z [ERR] appended\n   at Some.Frame()\n");
        await WaitUntil(() => events.OfType<TailRecord>().Any(r => r.Entry.Body == "appended"));

        await using (var truncate = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            truncate.SetLength(0);
        }

        await File.AppendAllTextAsync(path, "2026-12-04 10:00:02Z [INF] after truncate\n");
        await tail.WaitAsync(cts.Token);

        var appended = events.OfType<TailRecord>().Single(r => r.Entry.Body == "appended").Entry;
        Assert.Contains("Some.Frame", appended.RawRecord);
        Assert.Contains(events, e => e is TailNotice { Kind: TailNoticeKind.Truncated });
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition was not met in time.");
            }

            await Task.Delay(25);
        }
    }
}
