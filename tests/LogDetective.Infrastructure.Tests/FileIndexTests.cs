using System.Text;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Search;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Files;
using LogDetective.Infrastructure.Files.Indexing;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Files.Reading;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogDetective.Infrastructure.Tests;

/// <summary>An index must only save time: every test compares with a search that reads the whole file.</summary>
public abstract class FileIndexTestBase : IDisposable
{
    protected static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    protected readonly TempDir _dir = new();
    protected readonly FileConnectorOptions _options = new() { AssumeUtcForUnzoned = true, MinIndexedFileBytes = 1 };

    private ((string, long, DateTime, string, bool) Key, List<LogEntry> Entries) _complete;

    protected string IndexDirectory => Path.Combine(_dir.Path, "index");

    protected FileIndexStore Store => new(IndexDirectory, _options);

    public void Dispose() => _dir.Dispose();

    protected FileLogConnector Connector(bool indexed = true, params IRecordParserProvider[] more) =>
        new(_options, new ParserFactory([new BuiltInParserProvider(), .. more]), indexed ? Store : new FileIndexStore((string?)null, _options), TimeProvider.System, NullLogger<FileLogConnector>.Instance);

    protected static LogSourceConfiguration Config(string path, string parser = "auto") => LogSourceConfiguration.From((FileSourceSettings.Paths, path), (FileSourceSettings.Parser, parser));

    protected static async Task<List<LogEntry>> SearchAsync(FileLogConnector connector, string path, LogQuery query, string parser = "auto")
    {
        var filter = LocalQueryFilter.Compile(query);
        return await connector.QueryAsync("s", Config(path, parser), new LogQuery { Hints = query }, default).Where(filter.Matches).ToListAsync();
    }

    /// <summary>How many records the connector returned before they were filtered.</summary>
    protected async Task<int> ReadCountAsync(string path, LogQuery query) => await Connector().QueryAsync("s", Config(path), new LogQuery { Hints = query }, default).CountAsync();

    protected async Task AssertSameAsync(string path, LogQuery query, string parser = "auto")
    {
        // The complete file is read once per content and settings.
        var file = new FileInfo(path);
        var key = (path, file.Length, file.LastWriteTimeUtc, parser, _options.AssumeUtcForUnzoned);
        if (_complete.Key != key)
        {
            _complete = (key, await Connector(indexed: false).QueryAsync("s", Config(path, parser), new LogQuery(), default).ToListAsync());
        }

        var expected = _complete.Entries.Where(LocalQueryFilter.Compile(query).Matches);
        var actual = await SearchAsync(Connector(), path, query, parser);
        Assert.Equal(expected.Select(Text), actual.Select(Text));
    }

    protected static string Text(LogEntry e) => $"{e.RecordId}|{e.Timestamp:O}|{e.Severity}|{e.TraceId}|{e.SpanId}|{e.Body}|{string.Join(";", e.Attributes.Select(a => a.Key + "=" + a.Value))}|{e.ParseDiagnostic}";

    protected static string TraceId(int i) => Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(BitConverter.GetBytes(i / 5)));

    protected static string Line(string format, int i, Random random)
    {
        var time = Start.AddSeconds(i).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var level = i % 997 == 0 ? "Error" : i % 7 == 0 ? "Warning" : "Information";
        var message = $"Sifariş {i} qəbul edildi, müştəri {random.Next(5000)} {(i % 4001 == 0 ? "ZAMAN AŞIMI Çox yavaş" : "ok")}";
        return format switch
        {
            "json" => $$"""{"timestamp":"{{time}}","level":"{{level}}","message":"{{message.Replace("ş", "\\u015f")}}","traceId":"{{TraceId(i)}}","spanId":"{{i:x16}}","customer":"c{{i % 3000}}"}""" + (i % 1500 == 0 ? "\n{broken" : ""),
            "text" => $"{time} [{level}] {message} trace_id={TraceId(i)}" + (i % 50 == 0 ? $"\nSystem.TimeoutException: slow {i}\n   at App.Main{i}()" : ""),
            "csv" => $"{time},{level},\"{message}{(i % 300 == 0 ? "\nsecond line, with \"\"quotes\"\"" : "")}\",{TraceId(i)}",
            _ => (i % 4000 == 0 ? $"#Date: 2026-12-0{1 + (i / 4000)} 00:00:00\n#Fields: time cs-method cs-uri-stem sc-status{(i % 8000 == 0 ? " x-trace" : "")}\n" : "") +
                 $"{Start.AddSeconds(i):HH:mm:ss} GET /orders/{i} {(i % 997 == 0 ? 500 : 200)}{(i / 4000 % 2 == 0 ? " " + TraceId(i) : "")}",
        };
    }

    protected static string Lines(string format, int from, int count, int seed = 1)
    {
        var random = new Random(seed + from);
        return string.Concat(Enumerable.Range(from, count).Select(i => Line(format, i, random) + "\n"));
    }

    protected static IEnumerable<LogQuery> Queries()
    {
        yield return new LogQuery();
        yield return new LogQuery { From = Start.AddSeconds(9000), To = Start.AddSeconds(9100) };
        yield return new LogQuery { To = Start.AddSeconds(5) };
        yield return new LogQuery { From = Start.AddSeconds(15_990), To = Start.AddSeconds(16_010) };
        yield return new LogQuery { SearchText = "orders/12345" };
        yield return new LogQuery { From = Start.AddDays(40) };
        yield return new LogQuery { Severities = new HashSet<LogSeverity> { LogSeverity.Error } };
        yield return new LogQuery { SearchText = "zaman aşımı ÇOX" };
        yield return new LogQuery { SearchText = "Sifariş 12000 " };
        yield return new LogQuery { SearchText = "orders/7777" };
        yield return new LogQuery { SearchText = "ok" };
        yield return new LogQuery { SearchText = "App\\.Main10(00|50)", SearchMode = SearchMode.Regex };
        yield return new LogQuery { SearchText = "Main10050", CaseSensitive = true };
        yield return new LogQuery { SearchText = TraceId(6000).ToUpperInvariant() };
        yield return new LogQuery { CorrelationValue = TraceId(9999) };
        yield return new LogQuery { CorrelationValue = Guid.ParseExact(TraceId(9999), "N").ToString("B") };
        yield return new LogQuery { CorrelationValue = $"{7000:x16}" };
        yield return new LogQuery { OnlyMalformed = true };
        yield return new LogQuery { Filters = [new LogFilter(WellKnownFields.TraceId, FilterOperator.Equals, TraceId(50))] };
        yield return new LogQuery { Filters = [new LogFilter("customer", FilterOperator.Equals, "c42"), new LogFilter(WellKnownFields.Body, FilterOperator.NotContains, "Sifariş 42 ")] };
        yield return new LogQuery { Filters = [new LogFilter(WellKnownFields.ExceptionType, FilterOperator.StartsWith, "system.time")], From = Start.AddSeconds(11_900) };
    }
}

/// <summary>One class per format, so they run at the same time.</summary>
public abstract class FileIndexFormatTests(string format, string encoding) : FileIndexTestBase
{
    [Fact]
    public async Task Results_are_the_same_with_and_without_index()
    {
        // The encoding only matters for positions in the file, so every third kind of query is enough for the others.
        var queries = Queries().Where((_, i) => encoding == "utf-8" || i % 3 == 1).ToList();
        var header = format == "csv" ? "time,level,message,traceId\n" : string.Empty;
        var path = _dir.File(format == "csv" ? "app.csv" : "app.log", header + Lines(format, 0, 16_000), Encoding.GetEncoding(encoding));

        // The first search makes the index, the others use it.
        foreach (var query in queries)
        {
            await AssertSameAsync(path, query);
        }

        Assert.Equal(1, Store.Count);

        // The file grows, with an unfinished last line.
        await File.AppendAllTextAsync(path, Lines(format, 16_000, 6_000) + Line(format, 22_000, new Random(1))[..20], new UnicodeEncodingWithoutMark(encoding).Value);
        foreach (var query in queries)
        {
            await AssertSameAsync(path, query);
        }
    }

    /// <summary>Appending must not write a second byte order mark.</summary>
    private sealed record UnicodeEncodingWithoutMark(string Name)
    {
        public Encoding Value => Name switch { "utf-16" => new UnicodeEncoding(false, false), "utf-16BE" => new UnicodeEncoding(true, false), _ => new UTF8Encoding(false) };
    }
}

public sealed class JsonIndexTests() : FileIndexFormatTests("json", "utf-8");

public sealed class TextIndexTests() : FileIndexFormatTests("text", "utf-8");

public sealed class Utf16IndexTests() : FileIndexFormatTests("text", "utf-16");

public sealed class Utf16BigEndianIndexTests() : FileIndexFormatTests("text", "utf-16BE");

public sealed class CsvIndexTests() : FileIndexFormatTests("csv", "utf-8");

public sealed class W3cIndexTests() : FileIndexFormatTests("w3c", "utf-8");

public sealed class DamagedIndexTests : FileIndexTestBase
{
    [Fact]
    public async Task Damaged_index_never_changes_the_result()
    {
        var path = _dir.File("app.log", Lines("w3c", 0, 40_000));
        await AssertSameAsync(path, new LogQuery());
        var index = Directory.GetFiles(IndexDirectory).Single();
        var valid = await File.ReadAllBytesAsync(index);
        Assert.True(valid.Length > 5 * 16_000);
        var random = new Random(3);
        for (var i = 0; i < 24; i++)
        {
            var damaged = (byte[])valid.Clone();
            if (i % 4 == 0)
            {
                // An interrupted write.
                damaged = damaged[..random.Next(damaged.Length)];
            }
            else
            {
                damaged[random.Next(damaged.Length)] ^= 0x55;
            }

            await File.WriteAllBytesAsync(index, damaged);
            await AssertSameAsync(path, i % 2 == 0 ? new LogQuery { SearchText = "orders/5777" } : new LogQuery { From = Start.AddSeconds(30_000), To = Start.AddSeconds(30_100) });
        }

        await AssertSameAsync(path, new LogQuery());
    }
}

public sealed class FileIndexTests : FileIndexTestBase
{
    [Fact]
    public async Task Blocks_without_matches_are_not_read()
    {
        var path = _dir.File("app.log", Lines("json", 0, 20_000));
        Assert.True(await ReadCountAsync(path, new LogQuery()) > 20_000);
        Assert.InRange(await ReadCountAsync(path, new LogQuery { From = Start.AddSeconds(9000), To = Start.AddSeconds(9001) }), 1, 5000);
        Assert.InRange(await ReadCountAsync(path, new LogQuery { SearchText = "Main10050" }), 0, 3000);
        Assert.InRange(await ReadCountAsync(path, new LogQuery { CorrelationValue = TraceId(9999) }), 1, 5000);
    }

    [Fact]
    public async Task Replaced_and_edited_files_get_a_new_index()
    {
        var path = _dir.File("app.log", Lines("json", 0, 16_000));
        await AssertSameAsync(path, new LogQuery());

        // Other content, longer.
        _dir.File("app.log", Lines("json", 100, 17_000, seed: 5));
        await AssertSameAsync(path, new LogQuery { SearchText = "Sifariş 9000" });

        // Shorter.
        _dir.File("app.log", Lines("json", 100, 9_000, seed: 5));
        await AssertSameAsync(path, new LogQuery { SearchText = "Sifariş 9000" });

        // The same length, one word in the middle changed.
        var text = await File.ReadAllTextAsync(path);
        var middle = text.IndexOf("Information", text.Length / 2, StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, text[..middle] + "Error      " + text[(middle + 11)..]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        await AssertSameAsync(path, new LogQuery { Severities = new HashSet<LogSeverity> { LogSeverity.Error } });
    }

    [Fact]
    public async Task Other_settings_do_not_use_the_same_index()
    {
        var path = _dir.File("app.log", string.Concat(Enumerable.Range(0, 12_000).Select(i => $"{Start.AddSeconds(i):yyyy-MM-dd HH:mm:ss} INFO message {i} with some more text to fill the block\n")));
        var query = new LogQuery { From = Start.AddSeconds(100), To = Start.AddSeconds(200) };
        await AssertSameAsync(path, query);
        _options.AssumeUtcForUnzoned = false;
        await AssertSameAsync(path, query);
        await AssertSameAsync(path, query, "plaintext");
        await AssertSameAsync(path, query, "csv");
    }

    [Fact]
    public async Task Parsers_that_cannot_continue_in_the_middle_are_not_indexed()
    {
        var path = _dir.File("app.log", Lines("text", 0, 16_000));
        var provider = new CountingProvider();
        var entries = await Connector(true, provider).QueryAsync("s", Config(path, CountingProvider.Id), new LogQuery { Hints = new LogQuery { SearchText = "nothing" } }, default).ToListAsync();
        Assert.True(entries.Count > 16_000);
        Assert.Equal(0, Store.Count);
    }

    private sealed class CountingProvider : IRecordParserProvider, IRecordParser
    {
        public const string Id = "test.counting";

        string IRecordParser.Id => Id;

        public IReadOnlyList<ParserDescriptor> Available => [new(Id, "Counting")];

        public IRecordParser? TryCreate(ParserRequest request) => request.Format.ParserId == Id ? this : null;

        public bool IsRecordStart(string line) => true;

        public LogEntry Parse(RawRecord record, ParseContext context) => new() { SourceId = context.SourceId, RecordId = context.RecordId(record.FirstLineNumber), Body = record.Text };
    }

    [Fact]
    public async Task Size_limit_is_kept_and_old_indexes_go_first()
    {
        _options.MaxIndexBytes = 600_000;
        for (var i = 0; i < 3; i++)
        {
            var path = _dir.File($"app{i}.log", Lines("json", 0, 16_000));
            await AssertSameAsync(path, new LogQuery { SearchText = "Sifariş 1500" });
            Assert.InRange(Store.SizeOnDisk, 1, _options.MaxIndexBytes);
        }

        Assert.InRange(Store.Count, 1, 2);
        Store.Clear();
        Assert.Equal(0, Store.Count);
        _options.MaxIndexBytes = 0;
        await AssertSameAsync(Path.Combine(_dir.Path, "app1.log"), new LogQuery { SearchText = "Sifariş 1500" });
        Assert.Equal(0, Store.Count);
    }

    [Fact]
    public async Task Index_can_be_made_in_advance_with_progress_and_be_cancelled()
    {
        var path = _dir.File("app.log", Lines("json", 0, 16_000));
        _dir.File("array.json", "[{\"message\":\"x\"}]");
        var reports = new List<IndexProgress>();
        var progress = Substitute(reports.Add);
        using (var stopped = new CancellationTokenSource())
        {
            await stopped.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Connector().BuildIndexAsync(Config(_dir.Path), progress, stopped.Token));
        }

        reports.Clear();
        Assert.Equal(new IndexResult(1, 1), await Connector().BuildIndexAsync(Config(_dir.Path), progress, default));
        Assert.Equal(reports[^1].Total, reports[^1].Done);
        Assert.Equal(reports.Select(r => r.Done).Order(), reports.Select(r => r.Done));
        Assert.InRange(await ReadCountAsync(path, new LogQuery { SearchText = "Main10050" }), 0, 3000);
    }

    private static IProgress<IndexProgress> Substitute(Action<IndexProgress> report) => new Immediate(report);

    private sealed class Immediate(Action<IndexProgress> report) : IProgress<IndexProgress>
    {
        public void Report(IndexProgress value) => report(value);
    }

    [Fact]
    public async Task Simultaneous_searches_give_complete_results()
    {
        var path = _dir.File("app.log", Lines("json", 0, 16_000));
        var query = new LogQuery { SearchText = "ZAMAN" };
        var expected = await SearchAsync(Connector(indexed: false), path, query);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => SearchAsync(Connector(), path, i % 2 == 0 ? query : new LogQuery()))));
        for (var i = 0; i < 8; i += 2)
        {
            Assert.Equal(expected.Select(Text), results[i].Select(Text));
        }
    }

    [Fact]
    public void Characters_that_are_equal_without_case_have_the_same_form()
    {
        var byHash = Enumerable.Range(0, 0x10000).Select(c => (char)c).Where(c => !char.IsSurrogate(c))
            .GroupBy(c => StringComparer.OrdinalIgnoreCase.GetHashCode(c.ToString()));
        foreach (var group in byHash)
        {
            var first = group.First();
            Assert.All(group, c => Assert.True(BlockFilter.Fold(c) == BlockFilter.Fold(first) || !string.Equals(c.ToString(), first.ToString(), StringComparison.OrdinalIgnoreCase), $"{(int)c:x} {(int)first:x}"));
        }
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    [InlineData("windows-1252")]
    public async Task Line_positions_lead_back_to_the_same_line(string name)
    {
        var encoding = EncodingDetector.Resolve(name);
        var random = new Random(7);
        var text = string.Concat(Enumerable.Range(0, 3000).Select(i => new string((char)random.Next(' ', 250), random.Next(0, 90)) + (random.Next(3) switch { 0 => "\r\n", 1 => "\r", _ => "\n" })));
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
        var expected = new List<string>();
        using (var reference = new StreamReader(new MemoryStream(bytes), encoding))
        {
            while (reference.ReadLine() is { } line)
            {
                expected.Add(line);
            }
        }

        var found = new List<(string Line, long Position)>();
        using (var reader = new LineReader(new MemoryStream(bytes), encoding, 1000))
        {
            while (await reader.ReadLineAsync(default) is { } line)
            {
                found.Add((line, reader.LineStart));
            }
        }

        Assert.Equal(expected, found.Select(f => f.Line));
        foreach (var (line, position) in found.Where((_, i) => i % 97 == 0))
        {
            using var again = new LineReader(new MemoryStream(bytes) { Position = position }, encoding, 1000);
            Assert.Equal(line, await again.ReadLineAsync(default));
        }
    }

    [Fact]
    public async Task Lines_are_decoded_like_a_stream_reader_does()
    {
        // Random bytes, in particular sequences that are not valid UTF-8.
        var random = new Random(11);
        var bytes = new byte[300_000];
        random.NextBytes(bytes);
        using var reference = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false);
        using var reader = new LineReader(new MemoryStream(bytes), new UTF8Encoding(false), 1_000_000);
        while (reference.ReadLine() is { } line)
        {
            Assert.Equal(line, await reader.ReadLineAsync(default));
        }

        Assert.Null(await reader.ReadLineAsync(default));
    }
}
