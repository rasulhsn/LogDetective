using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using LogDetective.Application.Detection;
using LogDetective.Application.Masking;
using LogDetective.Application.Relationships;
using LogDetective.Application.Reporting;
using LogDetective.Application.Visualization;
using LogDetective.Domain.Detection;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Tests;

public class ReportTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly LogEntry[] Entries = Enumerable.Range(0, 60).Select(i =>
        TestData.Entry($"step {i} <script>alert(1)</script> password=hunter2", i % 7 == 0 ? LogSeverity.Error : LogSeverity.Information, T0.AddSeconds(i), service: i % 2 == 0 ? "web" : "orders",
            traceId: "0af7651916cd43dd8448eb211c80319c", spanId: $"00000000000000{i + 16:x2}",
            attributes: new Dictionary<string, object?> { ["duration_ms"] = 200L, ["parent_span_id"] = i == 0 ? null : "0000000000000010" })).ToArray();

    private static ReportContent Content()
    {
        var transaction = Assert.Single(new RelationshipEngine(new(new Definitions.WorkspaceDefinitions(), TimeProvider.System)).Analyze(Entries, CorrelationRule.Standard, new(), new Dictionary<string, string>(), default).Transactions);
        return new ReportContent
        {
            Title = "Şikayət №7 – ödəniş", WorkspaceName = "Shop", Summary = "Contact anna@example.com", Entries = Entries, Warnings = ["The source 'db' did not answer."],
            Findings = [new Finding("Slow", "password=hunter2", FindingSeverity.Critical, FindingBasis.SuspectedCause) { DetectorName = "d" }.WithEvidence(Entries)],
            Transaction = transaction, Map = ServiceMapBuilder.Build([transaction], new Dictionary<string, string>(), true, default),
            Timeline = EventTimelineBuilder.Build(Entries, TimelineLane.All[0], 30, 10),
            Bookmarks = [new Bookmark { Id = "b", Kind = BookmarkKind.Record, Target = Entries[3].RecordId, SourceId = "src", Title = "look here" }],
            Notes = [new InvestigationNote { Id = "n", Text = "token: abcdef123456789" }],
            Tables = [new ReportTable("LDQL result", ["user", "password"], [["anna", "x1y2"]], 9)],
            MaxRecords = 20,
        };
    }

    private static Report Build(bool mask)
    {
        var masker = new SensitiveDataMasker();
        masker.Configure(new MaskingOptions { IsEnabled = mask });
        return ReportBuilder.Build(Content(), masker, T0);
    }

    private static async Task<string> HtmlAsync(bool mask)
    {
        using var stream = new MemoryStream();
        await HtmlReportWriter.WriteAsync(Build(mask), stream, CancellationToken.None);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    [Fact]
    public async Task Html_contains_every_part_and_no_active_content()
    {
        var html = await HtmlAsync(false);
        foreach (var text in new[] { "Şikayət", "did not answer", "Suspected cause", "Service map", "Timeline", "look here", "Investigation notes", "LDQL result", "first 1 of 9 rows", "first 20 of 60 records", "can still have happened" })
        {
            Assert.Contains(text, System.Net.WebUtility.HtmlDecode(html));
        }

        Assert.DoesNotContain("<script", html);
        Assert.Contains("default-src 'none'", html);
        Assert.DoesNotMatch("(src|href)=", html);
        Assert.True(Regex.Count(html, "<svg") >= 5);
    }

    [Fact]
    public async Task Masking_reaches_text_tables_figures_and_notes()
    {
        Assert.Contains("hunter2", await HtmlAsync(false));
        var html = await HtmlAsync(true);
        foreach (var secret in new[] { "hunter2", "anna@example.com", "abcdef123456789", "x1y2" })
        {
            Assert.DoesNotContain(secret, html);
        }
    }

    [Fact]
    public void Pdf_has_valid_structure_and_embeds_used_glyphs_only()
    {
        using var stream = new MemoryStream();
        var fonts = new FakeFonts();
        new PdfReportWriter(fonts).Write(Build(true), stream, CancellationToken.None);
        var bytes = stream.ToArray();
        var text = Encoding.Latin1.GetString(bytes);
        Assert.StartsWith("%PDF-1.7", text);
        var table = int.Parse(Regex.Match(text, @"startxref\n(\d+)\n%%EOF").Groups[1].Value);
        Assert.StartsWith("xref", text[table..]);
        var offsets = Regex.Matches(text[table..], @"^(\d{10}) 00000 n", RegexOptions.Multiline).Select(m => int.Parse(m.Groups[1].Value)).ToList();
        for (var i = 0; i < offsets.Count; i++)
        {
            Assert.StartsWith($"{i + 1} 0 obj", text[offsets[i]..]);
        }

        Assert.True(Regex.Count(text, "/Type /Page ") > 2);
        Assert.Contains((ushort)'ş', fonts.Font.Requested);
        Assert.DoesNotContain((ushort)'€', fonts.Font.Requested);
        var content = Regex.Matches(text, @"/Length (\d+) /Filter /FlateDecode  >>\nstream\n").Select(m =>
        {
            using var zip = new ZLibStream(new MemoryStream(bytes, m.Index + m.Length, int.Parse(m.Groups[1].Value)), CompressionMode.Decompress);
            using var reader = new StreamReader(zip);
            return reader.ReadToEnd();
        }).ToList();
        Assert.Contains(content, c => c.Contains(Hex("Shop")));
        Assert.DoesNotContain(content, c => c.Contains(Hex("hunter2")));

        // Nothing is drawn below the page.
        Assert.All(content.SelectMany(c => Regex.Matches(c, @"(-?[\d.]+) (-?[\d.]+) Td")), m => Assert.InRange(double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), 20, 842));
    }

    [Fact]
    public void Empty_investigation_still_gives_a_report()
    {
        var report = ReportBuilder.Build(new ReportContent { Title = "t", WorkspaceName = "w", Entries = [], Findings = [], Timeline = EventTimeline.Empty, Map = ServiceMap.Empty }, new SensitiveDataMasker(), T0);
        using var stream = new MemoryStream();
        new PdfReportWriter(new FakeFonts()).Write(report, stream, CancellationToken.None);
        Assert.True(stream.Length > 500);
    }

    private static string Hex(string text) => string.Concat(text.Select(c => ((int)c).ToString("X4")));

    private sealed class FakeFonts : IReportFonts
    {
        public FakeFont Font { get; } = new();

        public IReadOnlyList<IReportFont> Regular => [Font];

        public IReadOnlyList<IReportFont> Bold => [new FakeFont()];
    }

    private sealed class FakeFont : IReportFont
    {
        public HashSet<ushort> Requested { get; } = [];

        public string Name => "Fake";

        public double Ascent => 0.9;

        public double Descent => 0.2;

        public ushort? GlyphOf(int codePoint) => codePoint < 0x3000 ? (ushort)codePoint : null;

        public double WidthOf(ushort glyph) => 0.5;

        public byte[] Subset(IReadOnlyCollection<ushort> glyphs)
        {
            Requested.UnionWith(glyphs);
            return [1, 2, 3];
        }
    }
}
