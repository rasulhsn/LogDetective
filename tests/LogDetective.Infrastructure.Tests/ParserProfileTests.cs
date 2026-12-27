using System.IO.Compression;
using System.Text;
using LogDetective.Application.Definitions;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Parsing;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;
using LogDetective.Infrastructure.Files;
using LogDetective.Infrastructure.Files.Indexing;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Files.Parsing.Profiles;
using LogDetective.Infrastructure.Files.Reading;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogDetective.Infrastructure.Tests;

public class ParserProfileTests
{
    private static readonly FileConnectorOptions Options = new() { AssumeUtcForUnzoned = true };
    private static readonly ParserProfileService Service = new(Options, TimeProvider.System);

    private static readonly ParserProfile Pipe = new()
    {
        Id = "pipe", Name = "Pipe", Kind = ParserProfileKind.Regex,
        Pattern = @"^(?<when>[^|]+)\|(?<lvl>\w)\|(?<svc>\w+)\|(?<msg>.*)$",
        Fields = [new("when", "timestamp"), new("lvl", "level"), new("svc", "service"), new("msg", "message")],
        TimestampFormats = ["dd.MM.yyyy HH:mm:ss"],
        LevelMap = new Dictionary<string, string> { ["E"] = "Error", ["A"] = "Critical" },
    };

    [Fact]
    public void Regex_profile_maps_fields_custom_timestamps_and_levels()
    {
        var preview = Service.Preview(Pipe, "05.12.2026 10:00:00|A|Billing|disk full\n   at Foo.Bar()\n05.12.2026 10:00:01|E|Billing|failed");

        Assert.Equal(2, preview.Records.Count);
        var first = preview.Records[0];
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero), first.Timestamp);
        Assert.Equal(LogSeverity.Critical, first.Severity);
        Assert.Equal("A", first.SeverityText);
        Assert.Equal("Billing", first.ServiceName);
        Assert.Equal("disk full", first.Body);
        Assert.Contains("Foo.Bar", first.StackTrace);
    }

    [Fact]
    public void Records_that_do_not_match_are_kept_as_malformed()
    {
        var preview = Service.Preview(Pipe, "garbage\n05.12.2026 10:00:01|E|Billing|failed");
        Assert.Equal(1, preview.Malformed);
        Assert.Equal("garbage", preview.Records[0].Body);
    }

    [Fact]
    public void Json_profile_reads_nested_paths()
    {
        var profile = new ParserProfile
        {
            Id = "j", Name = "J", Kind = ParserProfileKind.Json,
            Fields = [new("$.meta.at", "timestamp"), new("$.event.text", "message"), new("$.ids[1]", "order_id")],
        };

        var entry = Assert.Single(Service.Preview(profile, """{"meta":{"at":"2026-12-05T10:00:00Z"},"event":{"text":"hi"},"ids":[1,42]}""").Records);
        Assert.Equal("hi", entry.Body);
        Assert.Equal(42L, entry.Attributes["order_id"]);
        Assert.NotNull(entry.Timestamp);
    }

    [Fact]
    public void Xml_profile_reads_multiline_elements_with_undeclared_prefixes()
    {
        var profile = new ParserProfile
        {
            Id = "x", Name = "X", Kind = ParserProfileKind.Xml, RecordElement = "event",
            Fields = [new("@timestamp", "timestamp"), new("@level", "level"), new("properties/data/@value", "order")],
        };

        const string Xml =
            """
            <?xml version="1.0"?>
            <events>
            <log4j:event timestamp="1796464800000" level="ERROR">
              <log4j:message><![CDATA[line 1
            line 2]]></log4j:message>
              <log4j:properties><log4j:data name="o" value="77"/></log4j:properties>
            </log4j:event>
            <log4j:event timestamp="1796464801000" level="INFO"><log4j:message>ok</log4j:message></log4j:event>
            </events>
            """;

        var preview = Service.Preview(profile, Xml);
        Assert.Equal(2, preview.Records.Count);
        Assert.Equal(0, preview.Malformed);
        Assert.Equal("line 1\nline 2", preview.Records[0].Body);
        Assert.Equal("77", preview.Records[0].Attributes["order"]);
        Assert.Equal(LogSeverity.Error, preview.Records[0].Severity);
    }

    [Fact]
    public void Xml_entities_are_never_expanded()
    {
        var profile = new ParserProfile { Id = "x", Name = "X", Kind = ParserProfileKind.Xml, RecordElement = "event" };
        var preview = Service.Preview(profile, "<!DOCTYPE e [<!ENTITY x SYSTEM \"file:///c:/windows/win.ini\">]>\n<event><message>&x;</message></event>");
        Assert.Equal(1, preview.Malformed);
    }

    [Theory]
    [InlineData("(", "Pattern")]
    [InlineData("no groups", "named groups")]
    public void Invalid_patterns_are_explained(string pattern, string expected) =>
        Assert.Contains(Service.Validate(Pipe with { Pattern = pattern, Fields = [] }), e => e.Contains(expected));

    [Fact]
    public async Task A_file_source_uses_the_profile_of_the_open_workspace()
    {
        using var dir = new TempDir();
        var path = dir.File("app.log", "05.12.2026 10:00:00|E|Billing|failed\n");
        var definitions = new WorkspaceDefinitions();
        definitions.Use(Workspace.Create("w", DateTimeOffset.UtcNow) with { ParserProfiles = [Pipe] });
        var connector = new FileLogConnector(
            Options, new ParserFactory([new BuiltInParserProvider(), new ProfileParserProvider(definitions)]), new FileIndexStore((string?)null, Options), TimeProvider.System, NullLogger<FileLogConnector>.Instance);
        var config = LogSourceConfiguration.From((FileSourceSettings.Paths, path), (FileSourceSettings.Parser, Pipe.SettingValue));

        Assert.Empty(connector.ValidateConfiguration(config));
        var entries = await connector.QueryAsync("s", config, new LogQuery(), default).ToListAsync();
        Assert.Equal("Billing", Assert.Single(entries).ServiceName);

        definitions.Use(Workspace.Create("other", DateTimeOffset.UtcNow));
        Assert.Contains("no longer exists", Assert.Single(connector.ValidateConfiguration(config)));
    }

    [Fact]
    public async Task Lines_are_bounded_and_line_endings_are_understood()
    {
        using var reader = new LineReader(new MemoryStream(Encoding.UTF8.GetBytes("ab\r\ncd\ref\n\n" + new string('x', 100_000) + "\nend")), Encoding.UTF8, 10);
        var lines = new List<string>();
        while (await reader.ReadLineAsync(default) is { } line)
        {
            lines.Add(line);
        }

        Assert.Equal(["ab", "cd", "ef", "", "xxxxxxxxxx", "end"], lines);
        Assert.Equal(1, reader.TruncatedLines);
    }

    [Fact]
    public void Decompression_stops_at_the_limit()
    {
        var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(new byte[1_000_000]);
        }

        packed.Position = 0;
        using var guard = new DecompressionGuard(new GZipStream(packed, CompressionMode.Decompress), maxBytes: 100_000);
        Assert.Throws<InvalidDataException>(() => guard.CopyTo(Stream.Null));
    }
}
