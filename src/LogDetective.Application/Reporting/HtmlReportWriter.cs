using System.Globalization;
using System.Net;
using System.Text;

namespace LogDetective.Application.Reporting;

/// <summary>
/// Writes one self-contained HTML file. It has no scripts and loads nothing; a content security policy enforces that even
/// if log text should ever contain markup.
/// </summary>
public static class HtmlReportWriter
{
    private const string Style = """
        body{font:14px/1.5 'Segoe UI',Arial,sans-serif;color:#1F2328;max-width:1000px;margin:32px auto;padding:0 20px;overflow-wrap:anywhere}
        h1{font-size:24px;margin:0 0 4px}h2{font-size:19px;margin:30px 0 8px;border-bottom:1px solid #D5D9E0;padding-bottom:4px}h3{font-size:15px;margin:20px 0 4px}
        p{margin:6px 0;white-space:pre-wrap}.muted,figcaption{color:#5F6671;font-size:12.5px}.strong{font-weight:600}
        .warning{background:#FFF3D6;border-left:4px solid #9A6A00;padding:6px 10px}
        table{border-collapse:collapse;width:100%;font-size:12.5px;margin:8px 0;table-layout:fixed}th,td{text-align:left;vertical-align:top;border:1px solid #D5D9E0;padding:4px 7px;white-space:pre-wrap}
        th{background:#F1F3F6}figure{margin:12px 0}svg{width:100%;height:auto;display:block}
        @media print{body{margin:0;max-width:none}h2,h3{break-after:avoid}tr,figure{break-inside:avoid}thead{display:table-header-group}}
        """;

    public static async Task WriteAsync(Report report, Stream output, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), 64 * 1024, leaveOpen: true);
        await writer.WriteAsync($"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <meta name="viewport" content="width=device-width"><title>{Encode(report.Title)}</title><style>{Style}</style></head><body><h1>{Encode(report.Title)}</h1>

            """);
        foreach (var block in report.Blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(block switch
            {
                HeadingBlock h => $"<h{h.Level + 1}>{Encode(h.Text)}</h{h.Level + 1}>",
                TextBlock t => $"<p{Class(t.Style)}>{(t.Style == TextStyle.Warning ? "⚠ " : string.Empty)}{Encode(t.Text)}</p>",
                TableBlock t => Table(t),
                FigureBlock f => $"<figure>{Svg(f.Drawing, f.Caption)}<figcaption>{Encode(f.Caption)}</figcaption></figure>",
                _ => throw new NotSupportedException(block.GetType().Name),
            });
        }

        await writer.WriteAsync("</body></html>");
    }

    private static string Class(TextStyle style) => style switch
    {
        TextStyle.Muted => " class=\"muted\"",
        TextStyle.Warning => " class=\"warning\"",
        TextStyle.Strong => " class=\"strong\"",
        _ => string.Empty,
    };

    private static string Table(TableBlock table)
    {
        var total = table.Columns.Sum(c => c.Weight);
        var html = new StringBuilder("<table><colgroup>");
        foreach (var column in table.Columns)
        {
            html.Append(CultureInfo.InvariantCulture, $"<col style=\"width:{100 * column.Weight / total:0.#}%\">");
        }

        html.Append("</colgroup><thead><tr>").AppendJoin(string.Empty, table.Columns.Select(c => $"<th>{Encode(c.Name)}</th>")).Append("</tr></thead><tbody>");
        foreach (var row in table.Rows)
        {
            html.Append("<tr>").AppendJoin(string.Empty, row.Select(v => $"<td>{Encode(v)}</td>")).Append("</tr>");
        }

        return html.Append("</tbody></table>").ToString();
    }

    private static string Svg(Drawing drawing, string caption)
    {
        var svg = new StringBuilder();
        svg.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {drawing.Width:0.##} {drawing.Height:0.##}\" role=\"img\" aria-label=\"{Encode(caption)}\" font-family=\"'Segoe UI',Arial,sans-serif\">");
        foreach (var shape in drawing.Shapes)
        {
            FormattableString text = shape switch
            {
                LineShape l => $"<line x1=\"{l.X1:0.##}\" y1=\"{l.Y1:0.##}\" x2=\"{l.X2:0.##}\" y2=\"{l.Y2:0.##}\" stroke=\"{l.Color}\" stroke-width=\"{l.Thickness:0.##}\"{Dash(l.IsDashed)}/>",
                BoxShape b => $"<rect x=\"{b.X:0.##}\" y=\"{b.Y:0.##}\" width=\"{Math.Max(0, b.Width):0.##}\" height=\"{Math.Max(0, b.Height):0.##}\" rx=\"1.5\" fill=\"{b.Fill ?? "none"}\" stroke=\"{b.Stroke ?? "none"}\"{Dash(b.IsDashed)}/>",
                CircleShape c => $"<circle cx=\"{c.X:0.##}\" cy=\"{c.Y:0.##}\" r=\"{c.Radius:0.##}\" fill=\"{c.Fill ?? "none"}\" stroke=\"{c.Stroke ?? "none"}\"/>",
                PolygonShape p => $"<polygon points=\"{string.Join(' ', p.Points.Select(q => string.Create(CultureInfo.InvariantCulture, $"{q.X:0.##},{q.Y:0.##}")))}\" fill=\"{p.Fill}\"/>",
                LabelShape t => $"<text x=\"{t.X:0.##}\" y=\"{t.Y:0.##}\" font-size=\"{t.Size:0.##}\" fill=\"{t.Color}\"{(t.IsBold ? " font-weight=\"600\"" : string.Empty)}{Anchor(t.Anchor)}>{Encode(t.Text)}</text>",
                _ => throw new NotSupportedException(shape.GetType().Name),
            };
            svg.Append(text.ToString(CultureInfo.InvariantCulture));
        }

        return svg.Append("</svg>").ToString();
    }

    private static string Dash(bool isDashed) => isDashed ? " stroke-dasharray=\"4 3\"" : string.Empty;

    private static string Anchor(TextAnchor anchor) => anchor switch
    {
        TextAnchor.Middle => " text-anchor=\"middle\"",
        TextAnchor.End => " text-anchor=\"end\"",
        _ => string.Empty,
    };

    /// <summary>Control characters are not allowed in HTML and say nothing to a reader.</summary>
    private static string Encode(string text) =>
        WebUtility.HtmlEncode(string.Concat(text.Select(c => char.IsControl(c) && c is not ('\n' or '\t') ? c == '\r' ? string.Empty : "·" : c.ToString())));
}
