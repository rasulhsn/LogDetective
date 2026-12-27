using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace LogDetective.Application.Reporting;

/// <summary>A font that can be embedded. Implemented by the platform, because the font files belong to it.</summary>
public interface IReportFont
{
    string Name { get; }

    /// <summary>In units of the font size.</summary>
    double Ascent { get; }

    double Descent { get; }

    /// <summary>Glyph of a character, or null when the font does not have it.</summary>
    ushort? GlyphOf(int codePoint);

    double WidthOf(ushort glyph);

    /// <summary>A TrueType file with at least these glyphs. Glyph numbers do not change.</summary>
    byte[] Subset(IReadOnlyCollection<ushort> glyphs);
}

/// <summary>Fonts in the order in which they are tried for a character.</summary>
public interface IReportFonts
{
    IReadOnlyList<IReportFont> Regular { get; }

    IReadOnlyList<IReportFont> Bold { get; }
}

/// <summary>
/// Writes a report as a PDF on A4 with embedded fonts, so every alphabet the fonts contain can be read, searched and
/// copied. Right-to-left and combining scripts are written in the order of their characters.
/// </summary>
public sealed class PdfReportWriter(IReportFonts fonts)
{
    private const double PageWidth = 595;
    private const double PageHeight = 842;
    private const double Margin = 42;
    private const double ContentWidth = PageWidth - (2 * Margin);
    private const int MaxCellLines = 14;

    public void Write(Report report, Stream output, CancellationToken cancellationToken)
    {
        var layout = new Layout(fonts);
        layout.Paragraph(report.Title, 18, ReportColors.Text, bold: true, after: 4);
        for (var i = 0; i < report.Blocks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (report.Blocks[i])
            {
                case HeadingBlock h:
                    // A heading at the bottom of a page would be separated from its content.
                    var next = i + 1 < report.Blocks.Count && report.Blocks[i + 1] is FigureBlock figure ? Math.Min(400, FigureHeight(figure)) : 40;
                    layout.Space(h.Level == 1 ? 14 : 8);
                    layout.Reserve(next + 24);
                    layout.Paragraph(h.Text, h.Level == 1 ? 14 : 11, ReportColors.Text, bold: true, after: 4);
                    break;
                case TextBlock { Style: TextStyle.Warning } t:
                    layout.Warning(t.Text);
                    break;
                case TextBlock t:
                    layout.Paragraph(t.Text, t.Style == TextStyle.Muted ? 8.5 : 9.5, t.Style == TextStyle.Muted ? ReportColors.Muted : ReportColors.Text, t.Style == TextStyle.Strong, 4);
                    break;
                case TableBlock t:
                    layout.Table(t, cancellationToken);
                    break;
                case FigureBlock f:
                    layout.Figure(f);
                    break;
            }
        }

        layout.Save(report, output);
    }

    private static double FigureHeight(FigureBlock figure) => (figure.Drawing.Height * ContentWidth / figure.Drawing.Width) + 30;

    /// <summary>An embedded font and the glyphs of it that the document uses.</summary>
    private sealed class UsedFont(IReportFont font, string resource)
    {
        public IReportFont Font => font;

        public string Resource => resource;

        public SortedDictionary<ushort, int> Glyphs { get; } = [];
    }

    private sealed class Layout(IReportFonts fonts)
    {
        private readonly List<StringBuilder> _pages = [new()];
        private readonly List<UsedFont> _regular = fonts.Regular.Select((f, i) => new UsedFont(f, $"R{i}")).ToList();
        private readonly List<UsedFont> _bold = fonts.Bold.Select((f, i) => new UsedFont(f, $"B{i}")).ToList();

        /// <summary>Distance from the top of the page.</summary>
        private double _y = Margin;

        private StringBuilder Page => _pages[^1];

        public void Space(double height) => _y += _y > Margin ? height : 0;

        public void Reserve(double height)
        {
            if (_y + height > PageHeight - Margin - 14)
            {
                _pages.Add(new StringBuilder());
                _y = Margin;
            }
        }

        public void Paragraph(string text, double size, string color, bool bold, double after)
        {
            foreach (var line in Wrap(text, size, ContentWidth, bold))
            {
                Reserve(size * 1.4);
                DrawText(line, Margin, _y + size, size, color, bold);
                _y += size * 1.4;
            }

            _y += after;
        }

        public void Warning(string text)
        {
            const double size = 9;
            var lines = Wrap(text, size, ContentWidth - 34, false);
            for (var i = 0; i < lines.Count; i++)
            {
                Reserve(size * 1.5);
                Fill(Margin, _y, ContentWidth, size * 1.5, ReportColors.WarningBackground);
                Fill(Margin, _y, 3, size * 1.5, ReportColors.Warning);
                if (i == 0)
                {
                    DrawText("!", Margin + 10, _y + size + 1, size, ReportColors.Warning, true);
                }

                DrawText(lines[i], Margin + 20, _y + size + 1, size, ReportColors.Text, false);
                _y += size * 1.5;
            }

            _y += 4;
        }

        public void Table(TableBlock table, CancellationToken cancellationToken)
        {
            const double size = 7.5;
            const double line = size * 1.35;
            const double padding = 3;
            var total = table.Columns.Sum(c => c.Weight);
            var widths = table.Columns.Select(c => ContentWidth * c.Weight / total).ToList();
            Header();
            foreach (var row in table.Rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var cells = row.Select((v, i) => Limit(Wrap(v, size, widths[i] - (2 * padding), false))).ToList();
                var height = (Math.Max(1, cells.Max(c => c.Count)) * line) + (2 * padding);
                var page = _pages.Count;
                Reserve(height);
                if (_pages.Count > page)
                {
                    Header();
                }

                Row(cells, height, false);
            }

            _y += 6;

            void Header()
            {
                var cells = table.Columns.Select((c, i) => Limit(Wrap(c.Name, size, widths[i] - (2 * padding), true))).ToList();
                var height = (cells.Max(c => c.Count) * line) + (2 * padding);
                Reserve(height + 30);
                Fill(Margin, _y, ContentWidth, height, ReportColors.HeaderBackground);
                Row(cells, height, true);
            }

            void Row(List<List<string>> cells, double height, bool bold)
            {
                var x = Margin;
                for (var i = 0; i < cells.Count; i++)
                {
                    for (var l = 0; l < cells[i].Count; l++)
                    {
                        DrawText(cells[i][l], x + padding, _y + padding + size + (l * line) - 1, size, ReportColors.Text, bold);
                    }

                    x += widths[i];
                }

                _y += height;
                DrawLine(Margin, _y, Margin + ContentWidth, _y, ReportColors.Line, 0.5, false);
            }

            static List<string> Limit(List<string> lines) => lines.Count <= MaxCellLines ? lines : [.. lines.Take(MaxCellLines - 1), "…"];
        }

        public void Figure(FigureBlock figure)
        {
            Space(6);
            var drawing = figure.Drawing;
            var scale = Math.Min(ContentWidth / drawing.Width, (PageHeight - (2 * Margin) - 60) / drawing.Height);
            Reserve((drawing.Height * scale) + 24);
            var top = _y;
            foreach (var shape in drawing.Shapes)
            {
                switch (shape)
                {
                    case LineShape l:
                        DrawLine(X(l.X1), Y(l.Y1), X(l.X2), Y(l.Y2), l.Color, l.Thickness * scale, l.IsDashed);
                        break;
                    case BoxShape b:
                        if (b.Fill is { } fill)
                        {
                            Fill(X(b.X), Y(b.Y), b.Width * scale, b.Height * scale, fill);
                        }

                        if (b.Stroke is { } stroke)
                        {
                            Append($"{Color(stroke)} RG 0.6 w {(b.IsDashed ? "[3 2]" : "[]")} 0 d {X(b.X):0.##} {PageHeight - Y(b.Y) - (b.Height * scale):0.##} {b.Width * scale:0.##} {b.Height * scale:0.##} re S");
                        }

                        break;
                    case CircleShape c:
                        Circle(X(c.X), Y(c.Y), c.Radius * scale, c.Fill, c.Stroke);
                        break;
                    case PolygonShape p:
                        Append($"{Color(p.Fill)} rg");
                        for (var i = 0; i < p.Points.Count; i++)
                        {
                            Append($"{X(p.Points[i].X):0.##} {PageHeight - Y(p.Points[i].Y):0.##} {(i == 0 ? "m" : "l")}");
                        }

                        Append($"h f");
                        break;
                    case LabelShape t:
                        var size = t.Size * scale;
                        var width = t.Anchor == TextAnchor.Start ? 0 : Measure(t.Text, size, t.IsBold);
                        DrawText(t.Text, X(t.X) - (t.Anchor == TextAnchor.Middle ? width / 2 : width), Y(t.Y), size, t.Color, t.IsBold);
                        break;
                }
            }

            _y += (drawing.Height * scale) + 4;
            Paragraph(figure.Caption, 8, ReportColors.Muted, false, 8);

            double X(double x) => Margin + (x * scale);
            double Y(double y) => top + (y * scale);
        }

        private void Append(FormattableString text) => Page.Append(text.ToString(CultureInfo.InvariantCulture)).Append('\n');

        private static string Color(string hex) => string.Create(CultureInfo.InvariantCulture,
            $"{Convert.ToInt32(hex.Substring(1, 2), 16) / 255.0:0.###} {Convert.ToInt32(hex.Substring(3, 2), 16) / 255.0:0.###} {Convert.ToInt32(hex.Substring(5, 2), 16) / 255.0:0.###}");

        private void Fill(double x, double y, double width, double height, string color) =>
            Append($"{Color(color)} rg {x:0.##} {PageHeight - y - height:0.##} {width:0.##} {height:0.##} re f");

        private void DrawLine(double x1, double y1, double x2, double y2, string color, double thickness, bool dashed) =>
            Append($"{Color(color)} RG {thickness:0.##} w {(dashed ? "[3 2]" : "[]")} 0 d {x1:0.##} {PageHeight - y1:0.##} m {x2:0.##} {PageHeight - y2:0.##} l S");

        private void Circle(double x, double y, double r, string? fill, string? stroke)
        {
            var cy = PageHeight - y;
            var k = r * 0.5523;
            Append($"{Color(fill ?? "#FFFFFF")} rg {Color(stroke ?? "#FFFFFF")} RG 1 w [] 0 d {x + r:0.##} {cy:0.##} m");
            Append($"{x + r:0.##} {cy + k:0.##} {x + k:0.##} {cy + r:0.##} {x:0.##} {cy + r:0.##} c {x - k:0.##} {cy + r:0.##} {x - r:0.##} {cy + k:0.##} {x - r:0.##} {cy:0.##} c");
            Append($"{x - r:0.##} {cy - k:0.##} {x - k:0.##} {cy - r:0.##} {x:0.##} {cy - r:0.##} c {x + k:0.##} {cy - r:0.##} {x + r:0.##} {cy - k:0.##} {x + r:0.##} {cy:0.##} c {(fill is null ? "S" : stroke is null ? "f" : "B")}");
        }

        /// <param name="y">Baseline, from the top.</param>
        private void DrawText(string text, double x, double y, double size, string color, bool bold)
        {
            UsedFont? current = null;
            var hex = new StringBuilder();
            var position = x;
            var start = x;
            foreach (var rune in text.EnumerateRunes())
            {
                var (font, glyph) = Find(rune.Value, bold);
                if (font != current)
                {
                    Flush();
                    current = font;
                    start = position;
                }

                font.Glyphs.TryAdd(glyph, rune.Value);
                hex.Append(glyph.ToString("X4", CultureInfo.InvariantCulture));
                position += font.Font.WidthOf(glyph) * size;
            }

            Flush();

            void Flush()
            {
                if (current is not null && hex.Length > 0)
                {
                    Append($"BT /{current.Resource} {size:0.##} Tf {Color(color)} rg {start:0.##} {PageHeight - y:0.##} Td <{hex}> Tj ET");
                }

                hex.Clear();
            }
        }

        private double Measure(string text, double size, bool bold)
        {
            var width = 0.0;
            foreach (var rune in text.EnumerateRunes())
            {
                var (font, glyph) = Find(rune.Value, bold);
                width += font.Font.WidthOf(glyph);
            }

            return width * size;
        }

        private (UsedFont Font, ushort Glyph) Find(int codePoint, bool bold)
        {
            var candidates = bold ? _bold : _regular;
            foreach (var font in candidates)
            {
                if (font.Font.GlyphOf(codePoint) is { } glyph)
                {
                    return (font, glyph);
                }
            }

            // Never dropped silently: an unknown character is shown as a question mark.
            return (candidates[0], candidates[0].Font.GlyphOf('?') ?? 0);
        }

        private List<string> Wrap(string text, double size, double width, bool bold)
        {
            var lines = new List<string>();
            foreach (var paragraph in Clean(text).Split('\n'))
            {
                var line = new StringBuilder();
                var used = 0.0;
                foreach (var word in Words(paragraph))
                {
                    var length = Measure(word, size, bold);
                    if (used + Measure(word.TrimEnd(), size, bold) > width && line.Length > 0)
                    {
                        Break();
                    }

                    if (length <= width)
                    {
                        line.Append(word);
                        used += length;
                        continue;
                    }

                    // A word longer than the line, for example a path or an identifier.
                    foreach (var rune in word.EnumerateRunes())
                    {
                        var letter = Measure(rune.ToString(), size, bold);
                        if (used + letter > width && line.Length > 0)
                        {
                            Break();
                        }

                        line.Append(rune.ToString());
                        used += letter;
                    }
                }

                Break();

                void Break()
                {
                    lines.Add(line.ToString().TrimEnd());
                    line.Clear();
                    used = 0;
                }
            }

            return lines;
        }

        private static string Clean(string text) => string.Concat(text.ReplaceLineEndings("\n").Select(c => c == '\t' ? "    " : char.IsControl(c) && c != '\n' ? "·" : c.ToString()));

        private static IEnumerable<string> Words(string text)
        {
            var start = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == ' ' && (i + 1 == text.Length || text[i + 1] != ' '))
                {
                    yield return text[start..(i + 1)];
                    start = i + 1;
                }
            }

            if (start < text.Length)
            {
                yield return text[start..];
            }
        }

        // ---- File structure ------------------------------------------------------------------------------------

        public void Save(Report report, Stream output)
        {
            for (var i = 0; i < _pages.Count; i++)
            {
                // Written before the fonts are, because the footer uses glyphs too.
                var text = $"{i + 1} / {_pages.Count}";
                _y = 0;
                var page = _pages[i];
                var footer = new StringBuilder();
                _pages.Add(footer);
                DrawText(ReportCharts.Fit(report.Title, 400, 7.5), Margin, PageHeight - 26, 7.5, ReportColors.Muted, false);
                DrawText(text, PageWidth - Margin - Measure(text, 7.5, false), PageHeight - 26, 7.5, ReportColors.Muted, false);
                _pages.RemoveAt(_pages.Count - 1);
                page.Append(footer);
            }

            var file = new PdfFile(output);
            var catalog = file.Reserve();
            var pages = file.Reserve();
            var resources = file.Reserve();
            var fontObjects = _regular.Concat(_bold).Where(f => f.Glyphs.Count > 0).Select(f => (f.Resource, Id: WriteFont(file, f))).ToList();
            file.Write(resources, $"<< /Font << {string.Join(' ', fontObjects.Select(f => $"/{f.Resource} {f.Id} 0 R"))} >> >>");
            var ids = new List<int>();
            foreach (var page in _pages)
            {
                var content = file.WriteStream(Encoding.ASCII.GetBytes(page.ToString()), string.Empty);
                ids.Add(file.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 {PageWidth} {PageHeight}] /Resources {resources} 0 R /Contents {content} 0 R >>"));
            }

            file.Write(pages, $"<< /Type /Pages /Count {ids.Count} /Kids [{string.Join(' ', ids.Select(id => $"{id} 0 R"))}] >>");
            file.Write(catalog, $"<< /Type /Catalog /Pages {pages} 0 R >>");
            var info = file.Add($"<< /Title <FEFF{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(report.Title))}> /Producer (Log Detective) /CreationDate (D:{report.CreatedAt.UtcDateTime:yyyyMMddHHmmss}Z) >>");
            file.Finish(catalog, info);
        }

        private static int WriteFont(PdfFile file, UsedFont used)
        {
            var font = used.Font;
            var name = "LDRPRT+" + string.Concat(font.Name.Where(char.IsAsciiLetterOrDigit)) + used.Resource;
            var data = font.Subset(used.Glyphs.Keys);
            var fontFile = file.WriteStream(data, $"/Length1 {data.Length}");
            var (ascent, descent) = ((int)(font.Ascent * 1000), (int)(-font.Descent * 1000));
            var descriptor = file.Add($"<< /Type /FontDescriptor /FontName /{name} /Flags 32 /FontBBox [-500 {descent} 2000 {ascent}] /ItalicAngle 0 /Ascent {ascent} /Descent {descent} /CapHeight 700 /StemV 80 /FontFile2 {fontFile} 0 R >>");
            var widths = string.Join(' ', used.Glyphs.Keys.Select(g => string.Create(CultureInfo.InvariantCulture, $"{g} [{font.WidthOf(g) * 1000:0}]")));
            var descendant = file.Add($"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{name} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor {descriptor} 0 R /W [{widths}] /CIDToGIDMap /Identity >>");
            var map = new StringBuilder("/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Unicode def /CMapType 2 def 1 begincodespacerange <0000> <FFFF> endcodespacerange\n");
            foreach (var part in used.Glyphs.Chunk(100))
            {
                map.Append(CultureInfo.InvariantCulture, $"{part.Length} beginbfchar\n");
                foreach (var (glyph, codePoint) in part)
                {
                    map.Append(CultureInfo.InvariantCulture, $"<{glyph:X4}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(char.ConvertFromUtf32(codePoint)))}>\n");
                }

                map.Append("endbfchar\n");
            }

            var unicode = file.WriteStream(Encoding.ASCII.GetBytes(map.Append("endcmap CMapName currentdict /CMap defineresource pop end end").ToString()), string.Empty);
            return file.Add($"<< /Type /Font /Subtype /Type0 /BaseFont /{name} /Encoding /Identity-H /DescendantFonts [{descendant} 0 R] /ToUnicode {unicode} 0 R >>");
        }
    }

    /// <summary>Numbered objects and the table of their positions.</summary>
    private sealed class PdfFile
    {
        private readonly Stream _output;
        private readonly List<long> _offsets = [];
        private long _position;

        public PdfFile(Stream output)
        {
            _output = output;
            Text("%PDF-1.7\n");
            Bytes([(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
        }

        public int Reserve()
        {
            _offsets.Add(0);
            return _offsets.Count;
        }

        public int Add(string content)
        {
            var id = Reserve();
            Write(id, content);
            return id;
        }

        public void Write(int id, string content)
        {
            _offsets[id - 1] = _position;
            Text($"{id} 0 obj\n{content}\nendobj\n");
        }

        public int WriteStream(byte[] data, string entries)
        {
            using var compressed = new MemoryStream();
            using (var zip = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                zip.Write(data);
            }

            var id = Reserve();
            _offsets[id - 1] = _position;
            Text($"{id} 0 obj\n<< /Length {compressed.Length} /Filter /FlateDecode {entries} >>\nstream\n");
            Bytes(compressed.ToArray());
            Text("\nendstream\nendobj\n");
            return id;
        }

        public void Finish(int catalog, int info)
        {
            var table = _position;
            Text($"xref\n0 {_offsets.Count + 1}\n0000000000 65535 f \n");
            foreach (var offset in _offsets)
            {
                Text($"{offset.ToString("0000000000", CultureInfo.InvariantCulture)} 00000 n \n");
            }

            Text($"trailer\n<< /Size {_offsets.Count + 1} /Root {catalog} 0 R /Info {info} 0 R >>\nstartxref\n{table}\n%%EOF\n");
        }

        private void Text(string text) => Bytes(Encoding.ASCII.GetBytes(text));

        private void Bytes(byte[] bytes)
        {
            _output.Write(bytes);
            _position += bytes.Length;
        }
    }
}
