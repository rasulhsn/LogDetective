using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LogDetective.Application.Fields;
using LogDetective.Application.Visualization;
using LogDetective.Domain.Relationships;

namespace LogDetective.Desktop.Controls.Charts;

/// <summary>What the view needs to know about a node besides its numbers.</summary>
/// <param name="Size">0 to 1.</param>
/// <param name="Level">0 normal, 1 warning, 2 error, -1 neutral.</param>
/// <param name="IsActive">The service wrote records at the replay position.</param>
/// <param name="IsDimmed">Outside the highlighted path or the search text.</param>
public sealed record MapNodeStyle(double Size, int Level, bool IsActive, bool IsDimmed, string Caption);

/// <summary>
/// Draws a <see cref="ServiceMap"/> at given positions, flat or in perspective. Wheel: zoom. Drag: move (2D) or rotate
/// (3D), with Shift always move. Dragging a node in 2D places it.
/// </summary>
public sealed class ServiceMapView : ChartElement
{
    public static readonly DependencyProperty MapProperty = Register<ServiceMapView, ServiceMap?>(nameof(Map), null);
    public static readonly DependencyProperty PositionsProperty = Register<ServiceMapView, IReadOnlyList<GraphPoint>?>(nameof(Positions), null);
    public static readonly DependencyProperty StylesProperty = Register<ServiceMapView, IReadOnlyList<MapNodeStyle>?>(nameof(Styles), null);
    public static readonly DependencyProperty CameraProperty = Register<ServiceMapView, Camera>(
        nameof(Camera), Camera.Flat, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);
    public static readonly DependencyProperty Is3DProperty = Register<ServiceMapView, bool>(nameof(Is3D), false);
    public static readonly DependencyProperty SelectedNodeProperty = Register<ServiceMapView, int>(
        nameof(SelectedNode), -1, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);
    public static readonly DependencyProperty SelectedEdgeProperty = Register<ServiceMapView, int>(
        nameof(SelectedEdge), -1, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);
    public static readonly DependencyProperty NodeMovedCommandProperty = Register<ServiceMapView, ICommand?>(nameof(NodeMovedCommand), null);

    private Point _last;
    private int _dragNode = -1;
    private bool _isDragging;
    private (int Node, GraphPoint Position)? _moving;

    public ServiceMap? Map { get => (ServiceMap?)GetValue(MapProperty); set => SetValue(MapProperty, value); }

    public IReadOnlyList<GraphPoint>? Positions { get => (IReadOnlyList<GraphPoint>?)GetValue(PositionsProperty); set => SetValue(PositionsProperty, value); }

    public IReadOnlyList<MapNodeStyle>? Styles { get => (IReadOnlyList<MapNodeStyle>?)GetValue(StylesProperty); set => SetValue(StylesProperty, value); }

    public Camera Camera { get => (Camera)GetValue(CameraProperty); set => SetValue(CameraProperty, value); }

    public bool Is3D { get => (bool)GetValue(Is3DProperty); set => SetValue(Is3DProperty, value); }

    public int SelectedNode { get => (int)GetValue(SelectedNodeProperty); set => SetValue(SelectedNodeProperty, value); }

    public int SelectedEdge { get => (int)GetValue(SelectedEdgeProperty); set => SetValue(SelectedEdgeProperty, value); }

    /// <summary>Receives a <see cref="NodeMove"/> when a node was dropped.</summary>
    public ICommand? NodeMovedCommand { get => (ICommand?)GetValue(NodeMovedCommandProperty); set => SetValue(NodeMovedCommandProperty, value); }

    private double ViewSize => Math.Max(100, Math.Min(ActualWidth - 180, (ActualHeight - 110) * 1.4));

    protected override void OnRender(DrawingContext context)
    {
        DrawSurface(context);
        if (Map is not { } map || Positions is not { } positions || Styles is not { } styles || positions.Count != map.Nodes.Count || styles.Count != map.Nodes.Count)
        {
            return;
        }

        var points = Project(positions);
        for (var i = 0; i < map.Edges.Count; i++)
        {
            DrawEdge(context, map, i, points, styles);
        }

        // Far nodes first, so near ones cover them.
        foreach (var i in Enumerable.Range(0, map.Nodes.Count).OrderByDescending(n => points[n].Depth))
        {
            DrawNode(context, map.Nodes[i], styles[i], points[i], i == SelectedNode);
        }
    }

    private void DrawEdge(DrawingContext context, ServiceMap map, int index, ProjectedPoint[] points, IReadOnlyList<MapNodeStyle> styles)
    {
        var edge = map.Edges[index];
        var (from, to) = (ToPoint(points[edge.From]), ToPoint(points[edge.To]));
        var direction = to - from;
        if (direction.Length < 1)
        {
            return;
        }

        direction.Normalize();
        var normal = new Vector(-direction.Y, direction.X);

        // Calls in both directions run beside each other.
        var shift = map.Edges.Any(e => e.From == edge.To && e.To == edge.From) ? normal * 5 : default;
        from += (direction * Radius(styles[edge.From], points[edge.From])) + shift;
        to += (-direction * (Radius(styles[edge.To], points[edge.To]) + 2)) + shift;
        var selected = index == SelectedEdge;
        var color = selected ? Accent : edge.Errors > 0 ? Error : Muted;
        var width = 1 + Math.Min(3, Math.Log10(edge.Calls + 1));
        context.PushOpacity(styles[edge.From].IsDimmed || styles[edge.To].IsDimmed ? 0.15 : selected ? 1 : 0.8);
        context.DrawLine(Pen(color, width, edge.Kind == RelationshipKind.Inferred), from, to);
        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(to, true, true);
            g.LineTo(to - (direction * 10) + (normal * (3 + width)), true, false);
            g.LineTo(to - (direction * 10) - (normal * (3 + width)), true, false);
        }

        context.DrawGeometry(color, null, head);
        var label = Text(edge.Calls.ToString("N0") + (edge.Errors > 0 ? $" · ✕ {edge.Errors:N0}" : string.Empty) + (edge.Latency is { } l ? $" · {DurationText.Humanize(l)}" : string.Empty), 10.5, Muted);
        if ((to - from).Length > label.Width + 24)
        {
            var middle = from + ((to - from) / 2);
            var box = new Rect(middle.X - (label.Width / 2) - 3, middle.Y - (label.Height / 2), label.Width + 6, label.Height);
            context.DrawRectangle(Surface, null, box);
            context.DrawText(label, new Point(box.X + 3, box.Y));
        }

        context.Pop();
    }

    private void DrawNode(DrawingContext context, ServiceNode node, MapNodeStyle style, ProjectedPoint point, bool selected)
    {
        var center = ToPoint(point);
        var radius = Radius(style, point);
        var fill = style.Level switch { 0 => Success, 1 => Warning, 2 => Error, _ => Accent };
        context.PushOpacity(style.IsDimmed ? 0.2 : 1);
        if (style.IsActive)
        {
            context.DrawEllipse(Fade(Accent, 0.3), null, center, radius + 9, radius + 9);
        }

        context.DrawEllipse(Surface, null, center, radius + 2, radius + 2);
        context.DrawEllipse(Fade(fill, 0.3), Pen(selected ? Foreground : fill, selected ? 3 : 2), center, radius, radius);
        if (node.Members.Count > 1)
        {
            context.DrawEllipse(null, Pen(fill, 1), center, radius - 4, radius - 4);
        }

        if (node.Errors > 0)
        {
            var mark = Text("✕", 13, Error, bold: true);
            context.DrawText(mark, new Point(center.X - (mark.Width / 2), center.Y - (mark.Height / 2)));
        }

        var name = Text(node.Members.Count > 1 ? $"{node.Name} ({node.Members.Count})" : node.Name, 12.5, Foreground, bold: true, maxWidth: 170);
        context.DrawText(name, new Point(center.X - (name.Width / 2), center.Y + radius + 3));
        var caption = Text(style.Caption, 11, Muted, maxWidth: 190);
        context.DrawText(caption, new Point(center.X - (caption.Width / 2), center.Y + radius + 19));
        context.Pop();
    }

    private static double Radius(MapNodeStyle style, ProjectedPoint point) => (13 + (15 * style.Size)) * Math.Clamp(point.Scale, 0.6, 1.8);

    private ProjectedPoint[] Project(IReadOnlyList<GraphPoint> positions)
    {
        var camera = Camera;
        return positions.Select((p, i) => _moving is { } m && m.Node == i ? m.Position : p)
            .Select(p => Place(camera, p)).ToArray();
    }

    /// <summary>The flat view uses the whole width; the 3D view keeps the proportions so that rotation looks right.</summary>
    private ProjectedPoint Place(Camera camera, GraphPoint p)
    {
        var (scaleX, scaleY) = Is3D ? (1, 1) : Stretch();
        return camera.Project(new GraphPoint(p.X * scaleX, p.Y * scaleY, Is3D ? p.Z : 0), ActualWidth / 2, (ActualHeight / 2) - 12, ViewSize);
    }

    private (double X, double Y) Stretch() => (Math.Max(0.5, (ActualWidth - 180) / ViewSize), Math.Max(0.3, (ActualHeight - 110) / ViewSize));

    // ---- Mouse -------------------------------------------------------------------------------------------------

    internal override bool UsesWheel => true;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var p = e.GetPosition(this);
        SetCurrentValue(CameraProperty, Camera.ZoomAt(e.Delta > 0 ? 1.15 : 1 / 1.15, p.X - (ActualWidth / 2), p.Y - (ActualHeight / 2) + 12));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _last = e.GetPosition(this);
        _isDragging = false;
        _dragNode = NodeAt(_last);
        CaptureMouse();
        Focus();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!IsMouseCaptured)
        {
            ShowTip(p);
            return;
        }

        var delta = p - _last;
        if (!_isDragging && delta.Length < 4)
        {
            return;
        }

        _isDragging = true;
        _last = p;
        if (_dragNode >= 0 && !Is3D && Positions is { } positions)
        {
            var camera = Camera;
            var (x, y) = Stretch();
            _moving = (_dragNode, new GraphPoint(
                (p.X - (ActualWidth / 2) - camera.PanX) / (ViewSize * camera.Zoom * x), (p.Y - (ActualHeight / 2) + 12 - camera.PanY) / (ViewSize * camera.Zoom * y), positions[_dragNode].Z));
            InvalidateVisual();
        }
        else if (Is3D && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            SetCurrentValue(CameraProperty, Camera.Rotate(-delta.X * 0.008, delta.Y * 0.008));
        }
        else
        {
            SetCurrentValue(CameraProperty, Camera with { PanX = Camera.PanX + delta.X, PanY = Camera.PanY + delta.Y });
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        if (_moving is { } moved)
        {
            NodeMovedCommand?.Execute(new NodeMove(moved.Node, moved.Position));
            _moving = null;
            InvalidateVisual();
            return;
        }

        if (!_isDragging)
        {
            var node = NodeAt(e.GetPosition(this));
            SetCurrentValue(SelectedNodeProperty, node);
            SetCurrentValue(SelectedEdgeProperty, node >= 0 ? -1 : EdgeAt(e.GetPosition(this)));
        }
    }

    private void ShowTip(Point p)
    {
        string? tip = null;
        if (Map is { } map)
        {
            if (NodeAt(p) is >= 0 and var n)
            {
                var node = map.Nodes[n];
                tip = $"{node.Name}\n{node.Records:N0} records, {node.Errors:N0} errors" + (node.Latency is { } l ? $"\n95% of its spans took at most {DurationText.Humanize(l)}" : string.Empty) +
                      (node.Members.Count > 1 ? $"\nGroup of {string.Join(", ", node.Members)}" : string.Empty);
            }
            else if (EdgeAt(p) is >= 0 and var i)
            {
                var edge = map.Edges[i];
                tip = $"{map.Nodes[edge.From].Name} → {map.Nodes[edge.To].Name}\n{edge.Calls:N0} calls, {edge.Errors:N0} failed\n" +
                      (edge.Kind == RelationshipKind.Confirmed ? "Confirmed by span references" : "Inferred from the order of records");
            }
        }

        if (!Equals(ToolTip, tip))
        {
            ToolTip = tip;
        }
    }

    internal int NodeAt(Point p)
    {
        if (Positions is not { } positions || Styles is not { } styles || positions.Count != styles.Count)
        {
            return -1;
        }

        var points = Project(positions);
        return Enumerable.Range(0, points.Length).Where(i => (ToPoint(points[i]) - p).Length <= Radius(styles[i], points[i]) + 3).OrderBy(i => points[i].Depth).FirstOrDefault(-1);
    }

    private int EdgeAt(Point p)
    {
        if (Map is not { } map || Positions is not { } positions || positions.Count != map.Nodes.Count)
        {
            return -1;
        }

        var points = Project(positions);
        var best = (Index: -1, Distance: 7.0);
        for (var i = 0; i < map.Edges.Count; i++)
        {
            var a = ToPoint(points[map.Edges[i].From]);
            var line = ToPoint(points[map.Edges[i].To]) - a;
            var t = line.LengthSquared < 1 ? 0 : Math.Clamp(((p - a) * line) / line.LengthSquared, 0, 1);
            var distance = (p - (a + (line * t))).Length;
            if (distance < best.Distance)
            {
                best = (i, distance);
            }
        }

        return best.Index;
    }
}

public sealed record NodeMove(int Node, GraphPoint Position);
