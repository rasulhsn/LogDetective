using LogDetective.Application.Fields;
using LogDetective.Application.Tracing;
using LogDetective.Application.Visualization;
using LogDetective.Domain.Relationships;
using static LogDetective.Application.Reporting.ReportColors;

namespace LogDetective.Application.Reporting;

/// <summary>Draws the views of the visual investigation for a report. Long views are split, so they fit on pages.</summary>
public static class ReportCharts
{
    private const double Width = 720;
    private const int RowsPerDrawing = 34;

    public static IEnumerable<Drawing> Waterfall(TraceView trace, Func<string, int> series, int maxRows = 200)
    {
        const double left = 270;
        const double row = 20;
        var span = Math.Max(1, trace.Duration.TotalMilliseconds);
        double X(DateTimeOffset time) => left + ((Width - left - 90) * (time - trace.Start).TotalMilliseconds / span);
        foreach (var part in trace.Rows.Take(maxRows).Chunk(RowsPerDrawing))
        {
            var shapes = new List<Shape>();
            var height = (part.Length * row) + 26;
            for (var i = 0; i <= 4; i++)
            {
                var x = left + ((Width - left - 90) * i / 4);
                shapes.Add(new LineShape(x, 18, x, height, Line));
                shapes.Add(new LabelShape(x, 12, DurationText.Humanize(TimeSpan.FromMilliseconds(span * i / 4)), 9, Muted, Anchor: TextAnchor.Middle));
            }

            for (var i = 0; i < part.Length; i++)
            {
                var item = part[i];
                var y = 22 + (i * row);
                var indent = Math.Min(8, item.Depth) * 10;
                shapes.Add(new LabelShape(indent, y + 13, Fit($"{item.Service}  {item.Name}", left - indent - 10, 10), 10, Text));
                var color = item.HasError ? Error : Of(series(item.Service));
                var width = Math.Max(2, X(item.End) - X(item.Start));
                shapes.Add(new BoxShape(X(item.Start), y + 4, width, 11, item.IsDurationKnown ? color : null, color, IsDashed: !item.IsDurationKnown));
                if (item.IsCritical)
                {
                    shapes.Add(new LineShape(X(item.Start), y + 17, X(item.Start) + width, y + 17, Text));
                }

                shapes.Add(new LabelShape(X(item.Start) + width + 5, y + 13,
                    (item.HasError ? "✕ " : string.Empty) + (item.IsDurationKnown ? string.Empty : "≥ ") + DurationText.Humanize(item.Duration), 9, item.HasError ? Error : Muted));
            }

            yield return new Drawing(Width, height, shapes);
        }
    }

    public static IEnumerable<Drawing> Sequence(SequenceDiagram diagram, int maxRows = 200)
    {
        const double row = 24;
        const double header = 30;
        if (diagram.Participants.Count == 0)
        {
            yield break;
        }

        var width = Math.Max(Width, diagram.Participants.Count * 110.0);
        var lane = width / diagram.Participants.Count;
        double X(int participant) => lane * (participant + 0.5);
        foreach (var part in diagram.Messages.Take(maxRows).Chunk(RowsPerDrawing - 4))
        {
            var shapes = new List<Shape>();
            var height = header + (part.Length * row) + 10;
            for (var i = 0; i < diagram.Participants.Count; i++)
            {
                var box = Math.Min(lane - 8, 150);
                shapes.Add(new LineShape(X(i), 24, X(i), height, Line, IsDashed: true));
                shapes.Add(new BoxShape(X(i) - (box / 2), 2, box, 22, HeaderBackground, Line));
                shapes.Add(new LabelShape(X(i), 17, Fit(diagram.Participants[i], box - 10, 11), 11, Text, IsBold: true, Anchor: TextAnchor.Middle));
            }

            for (var i = 0; i < part.Length; i++)
            {
                AddMessage(shapes, part[i], header + (i * row) + 18, X, width);
            }

            yield return new Drawing(width, height, shapes);
        }
    }

    private static void AddMessage(List<Shape> shapes, DiagramMessage message, double y, Func<int, double> x, double width)
    {
        var inferred = message.Certainty != RelationshipKind.Confirmed;
        var color = message.HasError ? Error : inferred || message.Kind == DiagramMessageKind.Return ? Muted : Accent;
        var text = (message.HasError ? "✕ " : string.Empty) + (message.Text.Length == 0 ? "return" : message.Text) +
                   (message.Attempt > 1 ? $" (attempt {message.Attempt})" : string.Empty) + (message.Duration is { } d ? $"  {DurationText.Humanize(d)}" : string.Empty);
        var (from, to) = (x(message.From), x(message.To));
        if (message.From == message.To)
        {
            shapes.Add(new BoxShape(from - 3, y - 8, 6, 11, color));
            shapes.Add(new LabelShape(from + 8, y, Fit(text, width - from - 10, 9), 9, Text));
            return;
        }

        var direction = Math.Sign(to - from);
        var end = to - (direction * 2);
        shapes.Add(new LineShape(from, y, end, y, color, 1.2, inferred || message.Kind == DiagramMessageKind.Return));
        if (message.Kind == DiagramMessageKind.Synchronous)
        {
            shapes.Add(new PolygonShape([(end - (direction * 7), y - 3.5), (end, y), (end - (direction * 7), y + 3.5)], color));
        }
        else
        {
            shapes.Add(new LineShape(end - (direction * 7), y - 3.5, end, y, color, 1.2));
            shapes.Add(new LineShape(end - (direction * 7), y + 3.5, end, y, color, 1.2));
        }

        shapes.Add(new LabelShape(Math.Min(from, to) + 6, y - 4, Fit(text, Math.Abs(to - from) - 12, 9), 9, Text));
    }

    public static Drawing Map(ServiceMap map, IReadOnlyList<GraphPoint> positions)
    {
        const double height = 400;
        const double radius = 20;
        var shapes = new List<Shape>();
        var labels = new List<Shape>();
        var points = Scale(positions, 90, 45, Width - 180, height - 110);
        foreach (var edge in map.Edges.Where(e => e.From != e.To))
        {
            var (a, b) = (points[edge.From], points[edge.To]);
            var length = Math.Max(1, Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Y - a.Y) * (b.Y - a.Y))));
            var (ux, uy) = ((b.X - a.X) / length, (b.Y - a.Y) / length);
            var (x1, y1, x2, y2) = (a.X + (ux * radius), a.Y + (uy * radius), b.X - (ux * (radius + 2)), b.Y - (uy * (radius + 2)));
            var color = edge.Errors > 0 ? Error : Muted;
            shapes.Add(new LineShape(x1, y1, x2, y2, color, 1.5, edge.Kind != RelationshipKind.Confirmed));
            shapes.Add(new PolygonShape([(x2, y2), (x2 - (ux * 9) - (uy * 4.5), y2 - (uy * 9) + (ux * 4.5)), (x2 - (ux * 9) + (uy * 4.5), y2 - (uy * 9) - (ux * 4.5))], color));
            var text = $"{edge.Calls:N0}" + (edge.Errors > 0 ? $" · ✕ {edge.Errors:N0}" : string.Empty) + (edge.Latency is { } l ? $" · {DurationText.Humanize(l)}" : string.Empty);
            var (mx, my) = ((x1 + x2) / 2, (y1 + y2) / 2);
            labels.Add(new BoxShape(mx - (text.Length * 2.6), my - 8, text.Length * 5.2, 12, "#FFFFFF"));
            labels.Add(new LabelShape(mx, my + 1, text, 9, Muted, Anchor: TextAnchor.Middle));
        }

        for (var i = 0; i < map.Nodes.Count; i++)
        {
            var (node, p) = (map.Nodes[i], points[i]);
            shapes.Add(new CircleShape(p.X, p.Y, radius, node.Errors > 0 ? "#F6DEDD" : "#DCE8FB", node.Errors > 0 ? Error : Accent));
            labels.Add(new LabelShape(p.X, p.Y + radius + 13, Fit(node.Name, 170, 11), 11, Text, IsBold: true, Anchor: TextAnchor.Middle));
            labels.Add(new LabelShape(p.X, p.Y + radius + 25, $"{node.Records:N0} records, {node.Errors:N0} errors", 9, node.Errors > 0 ? Error : Muted, Anchor: TextAnchor.Middle));
        }

        return new Drawing(Width, height, [.. shapes, .. labels]);
    }

    public static Drawing Timeline(EventTimeline timeline)
    {
        const double left = 130;
        const double lane = 46;
        var shapes = new List<Shape>();
        var height = (timeline.Lanes.Count * lane) + 24;
        var slot = (Width - left - 10) / Math.Max(1, timeline.Intervals);
        var highest = Math.Max(1, timeline.Cells.SelectMany(c => c).Select(c => c.Count).DefaultIfEmpty(1).Max());
        for (var l = 0; l < timeline.Lanes.Count; l++)
        {
            var bottom = (l + 1) * lane;
            shapes.Add(new LabelShape(0, bottom - 4, Fit(timeline.Lanes[l], left - 10, 10), 10, Text));
            shapes.Add(new LineShape(left, bottom, Width - 10, bottom, Line));
            for (var i = 0; i < timeline.Intervals; i++)
            {
                if (timeline.Cells[l][i] is { Count: > 0 } cell)
                {
                    var full = Math.Max(1.5, (lane - 8) * cell.Count / highest);
                    var errors = cell.Errors == 0 ? 0 : Math.Max(1.5, full * cell.Errors / cell.Count);
                    var x = left + (i * slot);
                    var bar = Math.Max(0.8, slot - 1);
                    shapes.Add(new BoxShape(x, bottom - full, bar, full - errors, Of(0)));
                    if (errors > 0)
                    {
                        shapes.Add(new BoxShape(x, bottom - errors, bar, errors, Error));
                    }
                }
            }
        }

        for (var i = 0; i <= 4 && timeline.Intervals > 0; i++)
        {
            shapes.Add(new LabelShape(left + ((Width - left - 10) * i / 4), height - 8, $"{(timeline.Start + ((timeline.End - timeline.Start) * i / 4)).ToLocalTime():HH:mm:ss}", 9, Muted,
                Anchor: i == 0 ? TextAnchor.Start : i == 4 ? TextAnchor.End : TextAnchor.Middle));
        }

        return new Drawing(Width, height, shapes);
    }

    private static List<(double X, double Y)> Scale(IReadOnlyList<GraphPoint> positions, double x, double y, double width, double height)
    {
        if (positions.Count == 0)
        {
            return [];
        }

        var (minX, maxX, minY, maxY) = (positions.Min(p => p.X), positions.Max(p => p.X), positions.Min(p => p.Y), positions.Max(p => p.Y));
        return positions.Select(p => (
            maxX - minX < 1e-6 ? x + (width / 2) : x + (width * (p.X - minX) / (maxX - minX)),
            maxY - minY < 1e-6 ? y + (height / 2) : y + (height * (p.Y - minY) / (maxY - minY)))).ToList();
    }

    /// <summary>Shortens text by an average letter width; exact measuring would tie the drawing to one font.</summary>
    internal static string Fit(string text, double width, double size)
    {
        var letters = Math.Max(1, (int)(width / (size * 0.55)));
        return text.Length <= letters ? text : text[..Math.Max(1, letters - 1)] + "…";
    }
}
