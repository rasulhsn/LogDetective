using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LogDetective.Application.Visualization;

namespace LogDetective.Desktop.Controls.Charts;

public sealed record TimelineSelection(int Lane, int Interval);

public sealed record TimeSpanSelection(DateTimeOffset From, DateTimeOffset To);

/// <summary>
/// Shows an <see cref="EventTimeline"/> as a density grid or as columns in perspective. The part of a column that stands
/// for errors is red. Click: select. 2D drag: zoom into the time range. 3D drag: rotate, with Shift move. Wheel: zoom.
/// </summary>
public sealed class TimelineView : ChartElement
{
    private const double LabelWidth = 130;
    private const double AxisHeight = 22;

    // The box in which the 3D scene stands. Y points down.
    private const double HalfWidth = 0.75;
    private const double HalfDepth = 0.42;
    private const double Top = 0.42;
    private const double Floor = 0.2;

    public static readonly DependencyProperty TimelineProperty = Register<TimelineView, EventTimeline?>(nameof(Timeline), null);
    public static readonly DependencyProperty MetricProperty = Register<TimelineView, TimelineMetric?>(nameof(Metric), null);
    public static readonly DependencyProperty Is3DProperty = Register<TimelineView, bool>(nameof(Is3D), false);
    public static readonly DependencyProperty CameraProperty = Register<TimelineView, Camera>(
        nameof(Camera), Camera.Default3D, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);
    public static readonly DependencyProperty SelectedProperty = Register<TimelineView, TimelineSelection?>(
        nameof(Selected), null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);
    public static readonly DependencyProperty RangeCommandProperty = Register<TimelineView, ICommand?>(nameof(RangeCommand), null);
    public static readonly DependencyProperty CursorTimeProperty = Register<TimelineView, DateTimeOffset?>(nameof(CursorTime), null);

    private readonly List<(Rect Bounds, StreamGeometry? Shape, TimelineSelection Cell)> _hits = [];
    private Point? _down;
    private Point _last;
    private bool _isDragging;

    public EventTimeline? Timeline { get => (EventTimeline?)GetValue(TimelineProperty); set => SetValue(TimelineProperty, value); }

    public TimelineMetric? Metric { get => (TimelineMetric?)GetValue(MetricProperty); set => SetValue(MetricProperty, value); }

    public bool Is3D { get => (bool)GetValue(Is3DProperty); set => SetValue(Is3DProperty, value); }

    public Camera Camera { get => (Camera)GetValue(CameraProperty); set => SetValue(CameraProperty, value); }

    public TimelineSelection? Selected { get => (TimelineSelection?)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    /// <summary>Receives a <see cref="TimeSpanSelection"/>.</summary>
    public ICommand? RangeCommand { get => (ICommand?)GetValue(RangeCommandProperty); set => SetValue(RangeCommandProperty, value); }

    public DateTimeOffset? CursorTime { get => (DateTimeOffset?)GetValue(CursorTimeProperty); set => SetValue(CursorTimeProperty, value); }

    protected override void OnRender(DrawingContext context)
    {
        DrawSurface(context);
        _hits.Clear();
        if (Timeline is not { Intervals: > 0 } timeline || Metric is not { } metric || ActualWidth < 200 || ActualHeight < 60)
        {
            return;
        }

        var max = timeline.Cells.Max(l => l.Max(metric.Read));
        if (Is3D)
        {
            Draw3D(context, timeline, metric, max);
        }
        else
        {
            Draw2D(context, timeline, metric, max);
        }
    }

    // ---- 2D ----------------------------------------------------------------------------------------------------

    private void Draw2D(DrawingContext context, EventTimeline timeline, TimelineMetric metric, double max)
    {
        var width = (ActualWidth - LabelWidth - 8) / timeline.Intervals;
        var height = Math.Min(46, (ActualHeight - AxisHeight - 4) / timeline.Lanes.Count);
        for (var lane = 0; lane < timeline.Lanes.Count; lane++)
        {
            var y = 4 + (lane * height);
            context.DrawText(Text(timeline.Lanes[lane], 12, Foreground, maxWidth: LabelWidth - 14), new Point(6, y + (height / 2) - 9));
            for (var i = 0; i < timeline.Intervals; i++)
            {
                var cell = timeline.Cells[lane][i];
                var box = new Rect(LabelWidth + (i * width), y, Math.Max(1, width - (width > 5 ? 1 : 0)), Math.Max(1, height - 2));
                if (cell.Count == 0)
                {
                    context.DrawRectangle(Hover, null, box);
                    continue;
                }

                // The square root keeps quiet intervals visible next to busy ones.
                context.DrawRectangle(Fade(Accent, 0.2 + (0.8 * Math.Sqrt(max <= 0 ? 0 : metric.Read(cell) / max))), null, box);
                if (cell.Errors > 0)
                {
                    var part = Math.Max(3, box.Height * cell.Errors / cell.Count);
                    context.DrawRectangle(Error, null, new Rect(box.X, box.Bottom - part, box.Width, part));
                }

                var selection = new TimelineSelection(lane, i);
                _hits.Add((box, null, selection));
                if (Selected == selection)
                {
                    context.DrawRectangle(null, Pen(Foreground, 2), box);
                }
            }
        }

        var bottom = 4 + (timeline.Lanes.Count * height);
        var labels = Math.Max(1, (int)((ActualWidth - LabelWidth) / 110));
        for (var i = 0; i < labels; i++)
        {
            var x = LabelWidth + ((ActualWidth - LabelWidth - 8) * i / labels);
            context.DrawText(Text(TimeLabel(timeline, (double)i / labels), 11, Muted), new Point(x, bottom + 2));
        }

        if (CursorTime is { } cursor && cursor >= timeline.Start && cursor <= timeline.End)
        {
            var x = LabelWidth + ((cursor - timeline.Start) / (timeline.End - timeline.Start) * (ActualWidth - LabelWidth - 8));
            context.DrawLine(Pen(Accent, 1.5), new Point(x, 0), new Point(x, bottom));
        }

        if (_isDragging && _down is { } down)
        {
            context.DrawRectangle(Fade(Accent, 0.25), Pen(Accent), new Rect(new Point(down.X, 0), new Point(_last.X, bottom)));
        }
    }

    private static string TimeLabel(EventTimeline timeline, double fraction)
    {
        var range = timeline.End - timeline.Start;
        var time = (timeline.Start + (range * fraction)).ToLocalTime();
        return time.ToString(range.TotalDays > 2 ? "MM-dd HH:mm" : range.TotalMinutes > 5 ? "HH:mm:ss" : "HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---- 3D ----------------------------------------------------------------------------------------------------

    private void Draw3D(DrawingContext context, EventTimeline timeline, TimelineMetric metric, double max)
    {
        const double halfWidth = HalfWidth, halfDepth = HalfDepth, top = Top, floor = Floor;
        var camera = Camera;
        var (center, size) = Fit();
        Point P(double x, double y, double z) => ToPoint(camera.Project(new GraphPoint(x, y, z), center.X, center.Y, size));
        var lanes = timeline.Lanes.Count;
        var stepX = 2 * halfWidth / timeline.Intervals;
        var stepZ = 2 * halfDepth / lanes;

        // Floor with one line per lane.
        for (var lane = 0; lane <= lanes; lane++)
        {
            var z = halfDepth - (lane * stepZ);
            context.DrawLine(Pen(Line), P(-halfWidth, floor, z), P(halfWidth, floor, z));
        }

        for (var i = 0; i <= 6; i++)
        {
            var x = -halfWidth + (2 * halfWidth * i / 6);
            context.DrawLine(Pen(Line), P(x, floor, -halfDepth), P(x, floor, halfDepth));
        }

        // Columns stand on a grid, so drawing them from far to near hides exactly what is covered.
        var (sin, cos) = Math.SinCos(camera.Yaw);
        var laneOrder = Enumerable.Range(0, lanes);
        var intervalOrder = Enumerable.Range(0, timeline.Intervals);
        laneOrder = cos >= 0 ? laneOrder : laneOrder.Reverse();
        intervalOrder = sin >= 0 ? intervalOrder : intervalOrder.Reverse();
        var normal = new Palette(Accent);
        var error = new Palette(Error);
        var intervals = intervalOrder.ToArray();
        foreach (var lane in laneOrder)
        {
            var z1 = halfDepth - ((lane + 0.15) * stepZ);
            var z0 = halfDepth - ((lane + 0.85) * stepZ);
            foreach (var i in intervals)
            {
                var cell = timeline.Cells[lane][i];
                var value = metric.Read(cell);
                if (cell.Count == 0)
                {
                    continue;
                }

                var x0 = -halfWidth + ((i + 0.08) * stepX);
                var x1 = -halfWidth + ((i + 0.92) * stepX);
                var height = Math.Max(0.008, max <= 0 ? 0 : value / max * (floor + top));
                var split = floor - (height * (1 - ((double)cell.Errors / cell.Count)));
                var selection = new TimelineSelection(lane, i);
                var outline = Selected == selection ? Pen(Foreground, 2) : null;
                if (cell.Errors < cell.Count)
                {
                    Box(x0, x1, split, floor, z0, z1, normal, outline, selection);
                }

                if (cell.Errors > 0)
                {
                    Box(x0, x1, floor - height, split, z0, z1, error, outline, selection);
                }
            }
        }

        // Labels stand at the side that is turned to the viewer.
        var side = sin >= 0 ? halfWidth + 0.03 : -halfWidth - 0.03;
        for (var lane = 0; lane < lanes; lane++)
        {
            var label = Text(timeline.Lanes[lane], 11.5, Foreground, maxWidth: 140);
            var at = P(side, floor, halfDepth - ((lane + 0.5) * stepZ));
            context.DrawText(label, new Point(side > 0 ? at.X : at.X - label.Width, at.Y - 8));
        }

        var front = cos >= 0 ? -halfDepth - 0.04 : halfDepth + 0.04;
        for (var i = 0; i <= 3; i++)
        {
            var label = Text(TimeLabel(timeline, i / 3.0), 11, Muted);
            var at = P(-halfWidth + (2 * halfWidth * i / 3), floor, front);
            context.DrawText(label, new Point(at.X - (label.Width / 2), at.Y + 2));
        }

        context.DrawText(Text($"Height: {metric.Name}, at most {max:N0}", 11.5, Muted), new Point(10, 8));

        void Box(double x0, double x1, double y0, double y1, double z0, double z1, Palette palette, Pen? outline, TimelineSelection selection)
        {
            Face([P(x0, y0, z1), P(x1, y0, z1), P(x1, y0, z0), P(x0, y0, z0)], palette.Top);
            Face([P(x0, y0, z0), P(x1, y0, z0), P(x1, y1, z0), P(x0, y1, z0)], palette.Front);
            Face([P(x1, y0, z1), P(x0, y0, z1), P(x0, y1, z1), P(x1, y1, z1)], palette.Front);
            Face([P(x1, y0, z0), P(x1, y0, z1), P(x1, y1, z1), P(x1, y1, z0)], palette.Side);
            Face([P(x0, y0, z1), P(x0, y0, z0), P(x0, y1, z0), P(x0, y1, z1)], palette.Side);

            void Face(Point[] corners, Brush brush)
            {
                // Clockwise on the screen means that the face is turned to the viewer.
                var area = 0.0;
                for (var c = 0; c < 4; c++)
                {
                    var (a, b) = (corners[c], corners[(c + 1) % 4]);
                    area += (a.X * b.Y) - (b.X * a.Y);
                }

                if (area <= 0)
                {
                    return;
                }

                var shape = new StreamGeometry();
                using (var g = shape.Open())
                {
                    g.BeginFigure(corners[0], true, true);
                    g.PolyLineTo(corners[1..], true, false);
                }

                shape.Freeze();
                context.DrawGeometry(brush, outline, shape);
                _hits.Add((shape.Bounds, shape, selection));
            }
        }
    }

    /// <summary>
    /// Centre and size with which the whole scene and its labels are visible at the start. The size does not depend on the
    /// current camera, so that the scene does not grow and shrink while it is turned.
    /// </summary>
    private (Point Center, double Size) Fit()
    {
        const double sideLabels = 90, topLabel = 34, bottomLabel = 28;
        var corners = (from x in new[] { -HalfWidth, HalfWidth }
                       from y in new[] { -Top, Floor }
                       from z in new[] { -HalfDepth, HalfDepth }
                       select Camera.Default3D.Project(new GraphPoint(x, y, z), 0, 0, 1)).ToList();
        var (left, right, high, low) = (corners.Min(c => c.X), corners.Max(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.Y));
        var (width, height) = (ActualWidth - (2 * sideLabels), ActualHeight - topLabel - bottomLabel);
        var size = Math.Max(60, Math.Min(width / (right - left), height / (low - high)));
        return (new Point((ActualWidth / 2) - ((left + right) / 2 * size), topLabel + (height / 2) - ((high + low) / 2 * size)), size);
    }

    /// <summary>Three strengths of one hue, so that the sides of a column can be told apart.</summary>
    private sealed class Palette(Brush brush)
    {
        private readonly Color _color = (brush as SolidColorBrush)?.Color ?? Colors.Gray;

        public Brush Top => field ??= Shade(1);

        public Brush Front => field ??= Shade(0.8);

        public Brush Side => field ??= Shade(0.62);

        private SolidColorBrush Shade(double factor)
        {
            var result = new SolidColorBrush(Color.FromRgb((byte)(_color.R * factor), (byte)(_color.G * factor), (byte)(_color.B * factor)));
            result.Freeze();
            return result;
        }
    }

    // ---- Mouse -------------------------------------------------------------------------------------------------

    internal override bool UsesWheel => true;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var p = e.GetPosition(this);
        if (Is3D)
        {
            SetCurrentValue(CameraProperty, Camera.ZoomAt(e.Delta > 0 ? 1.15 : 1 / 1.15, p.X - Fit().Center.X, p.Y - Fit().Center.Y));
        }
        else if (Timeline is { Intervals: > 0 } timeline)
        {
            var at = Math.Clamp((p.X - LabelWidth) / (ActualWidth - LabelWidth), 0, 1);
            var range = timeline.End - timeline.Start;
            var next = range * (e.Delta > 0 ? 0.7 : 1.4);
            var from = timeline.Start + (range * at) - (next * at);
            RangeCommand?.Execute(new TimeSpanSelection(from, from + next));
        }

        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _down = _last = e.GetPosition(this);
        _isDragging = false;
        CaptureMouse();
        Focus();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_down is not { } down)
        {
            ShowTip(p);
            return;
        }

        if (!_isDragging && (p - down).Length < 4)
        {
            return;
        }

        _isDragging = true;
        var delta = p - _last;
        _last = p;
        if (!Is3D)
        {
            InvalidateVisual();
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            SetCurrentValue(CameraProperty, Camera with { PanX = Camera.PanX + delta.X, PanY = Camera.PanY + delta.Y });
        }
        else
        {
            SetCurrentValue(CameraProperty, Camera.Rotate(-delta.X * 0.008, delta.Y * 0.008));
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        if (!_isDragging)
        {
            SetCurrentValue(SelectedProperty, CellAt(e.GetPosition(this)));
        }
        else if (!Is3D && _down is { } down && Timeline is { Intervals: > 0 } timeline)
        {
            DateTimeOffset At(double x) => timeline.Start + ((timeline.End - timeline.Start) * Math.Clamp((x - LabelWidth) / (ActualWidth - LabelWidth - 8), 0, 1));
            RangeCommand?.Execute(new TimeSpanSelection(At(Math.Min(down.X, _last.X)), At(Math.Max(down.X, _last.X))));
        }

        _down = null;
        _isDragging = false;
        InvalidateVisual();
    }

    private void ShowTip(Point p)
    {
        string? tip = null;
        if (CellAt(p) is { } hit && Timeline is { } timeline && hit.Lane < timeline.Lanes.Count && hit.Interval < timeline.Intervals)
        {
            var cell = timeline.Cells[hit.Lane][hit.Interval];
            tip = $"{timeline.Lanes[hit.Lane]}\n{timeline.TimeAt(hit.Interval).ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}\n{cell.Count:N0} records, {cell.Errors:N0} errors" +
                  (cell.Timed > 0 ? $"\naverage duration {cell.TotalDuration.TotalMilliseconds / cell.Timed:N1} ms" : string.Empty);
        }

        if (!Equals(ToolTip, tip))
        {
            ToolTip = tip;
        }
    }

    /// <summary>The last drawn shape is the nearest one.</summary>
    internal TimelineSelection? CellAt(Point p)
    {
        for (var i = _hits.Count - 1; i >= 0; i--)
        {
            if (_hits[i].Bounds.Contains(p) && _hits[i].Shape?.FillContains(p) != false)
            {
                return _hits[i].Cell;
            }
        }

        return null;
    }
}

/// <summary>Records per interval with errors, incident markers and the replay position. Click or drag to seek.</summary>
public sealed class DensityBar : ChartElement
{
    public static readonly DependencyProperty TimelineProperty = Register<DensityBar, EventTimeline?>(nameof(Timeline), null);
    public static readonly DependencyProperty MarkersProperty = Register<DensityBar, IReadOnlyList<IncidentMarker>?>(nameof(Markers), null);
    public static readonly DependencyProperty PositionProperty = Register<DensityBar, DateTimeOffset>(
        nameof(Position), default, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);

    public DensityBar()
    {
        Height = 46;
        Cursor = Cursors.Hand;
    }

    public EventTimeline? Timeline { get => (EventTimeline?)GetValue(TimelineProperty); set => SetValue(TimelineProperty, value); }

    public IReadOnlyList<IncidentMarker>? Markers { get => (IReadOnlyList<IncidentMarker>?)GetValue(MarkersProperty); set => SetValue(MarkersProperty, value); }

    public DateTimeOffset Position { get => (DateTimeOffset)GetValue(PositionProperty); set => SetValue(PositionProperty, value); }

    protected override void OnRender(DrawingContext context)
    {
        DrawSurface(context);
        if (Timeline is not { Intervals: > 0 } timeline)
        {
            return;
        }

        var totals = timeline.Totals;
        var max = Math.Max(1, totals.Max(t => t.Count));
        var width = ActualWidth / totals.Count;
        for (var i = 0; i < totals.Count; i++)
        {
            if (totals[i].Count == 0)
            {
                continue;
            }

            var height = Math.Max(2, (ActualHeight - 14) * totals[i].Count / max);
            var errors = totals[i].Errors == 0 ? 0 : Math.Max(2, height * totals[i].Errors / totals[i].Count);
            var x = i * width;
            var w = Math.Max(1, width - (width > 4 ? 1 : 0));
            context.DrawRectangle(Fade(Accent, timeline.TimeAt(i) <= Position ? 0.9 : 0.35), null, new Rect(x, ActualHeight - height, w, height - errors));
            if (errors > 0)
            {
                context.DrawRectangle(Error, null, new Rect(x, ActualHeight - errors, w, errors));
            }
        }

        foreach (var marker in Markers ?? [])
        {
            context.DrawText(Text("⚑", 12, Error), new Point(Math.Clamp(X(timeline, marker.Time), 0, Math.Max(0, ActualWidth - 10)), -3));
        }

        var at = X(timeline, Position);
        context.DrawLine(Pen(Foreground, 2), new Point(at, 0), new Point(at, ActualHeight));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        Seek(e.GetPosition(this).X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var x = e.GetPosition(this).X;
        if (IsMouseCaptured)
        {
            Seek(x);
        }
        else if (Timeline is { Intervals: > 0 } timeline)
        {
            var marker = Markers?.FirstOrDefault(m => Math.Abs(X(timeline, m.Time) + 5 - x) < 8);
            var tip = marker is null ? $"{TimeAt(timeline, x).ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}" : $"{marker.Time.ToLocalTime():HH:mm:ss}  {marker.Text}";
            if (!Equals(ToolTip, tip))
            {
                ToolTip = tip;
            }
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    private void Seek(double x)
    {
        if (Timeline is { Intervals: > 0 } timeline)
        {
            SetCurrentValue(PositionProperty, TimeAt(timeline, x));
        }
    }

    private DateTimeOffset TimeAt(EventTimeline timeline, double x) => timeline.Start + ((timeline.End - timeline.Start) * Math.Clamp(x / Math.Max(1, ActualWidth), 0, 1));

    private double X(EventTimeline timeline, DateTimeOffset time) => Math.Clamp((time - timeline.Start) / (timeline.End - timeline.Start), 0, 1) * ActualWidth;
}
