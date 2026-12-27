using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LogDetective.Application.Fields;
using LogDetective.Application.Tracing;

namespace LogDetective.Desktop.Controls.Charts;

/// <summary>The bar of one waterfall row. Measured time is solid; time that is only observed is hatched by an outline.</summary>
public sealed class SpanBar : ChartElement
{
    public static readonly DependencyProperty SpanProperty = Register<SpanBar, TraceSpan?>(nameof(Span), null);
    public static readonly DependencyProperty SeriesIndexProperty = Register<SpanBar, int>(nameof(SeriesIndex), 0);
    public static readonly DependencyProperty FromProperty = Register<SpanBar, DateTimeOffset>(nameof(From), default);
    public static readonly DependencyProperty ToProperty = Register<SpanBar, DateTimeOffset>(nameof(To), default);
    public static readonly DependencyProperty CursorTimeProperty = Register<SpanBar, DateTimeOffset?>(nameof(CursorTime), null);

    public SpanBar()
    {
        Focusable = false;
        IsHitTestVisible = false;
        Height = 22;
    }

    public TraceSpan? Span { get => (TraceSpan?)GetValue(SpanProperty); set => SetValue(SpanProperty, value); }

    public int SeriesIndex { get => (int)GetValue(SeriesIndexProperty); set => SetValue(SeriesIndexProperty, value); }

    /// <summary>Visible time range, shared by every row.</summary>
    public DateTimeOffset From { get => (DateTimeOffset)GetValue(FromProperty); set => SetValue(FromProperty, value); }

    public DateTimeOffset To { get => (DateTimeOffset)GetValue(ToProperty); set => SetValue(ToProperty, value); }

    /// <summary>Position of the replay, or null.</summary>
    public DateTimeOffset? CursorTime { get => (DateTimeOffset?)GetValue(CursorTimeProperty); set => SetValue(CursorTimeProperty, value); }

    protected override void OnRender(DrawingContext context)
    {
        if (Span is not { } span || To <= From || ActualWidth < 10)
        {
            return;
        }

        var scale = ActualWidth / (To - From).TotalMilliseconds;
        double X(DateTimeOffset t) => Math.Clamp((t - From).TotalMilliseconds * scale, -5, ActualWidth + 5);
        var left = X(span.Start);
        var bar = new Rect(left, 5, Math.Max(3, X(span.End) - left), 12);
        var color = span.HasError ? Error : Series(SeriesIndex);
        var upcoming = CursorTime is { } now && span.Start > now;
        context.PushOpacity(upcoming ? 0.25 : 1);
        context.DrawRoundedRectangle(span.IsDurationKnown ? color : Fade(color, 0.25), span.IsDurationKnown ? null : Pen(color, 1, dashed: true), bar, 3, 3);
        if (span.IsCritical)
        {
            context.DrawRectangle(Foreground, null, new Rect(bar.X, 18.5, bar.Width, 1.5));
        }

        var label = Text((span.HasError ? "✕ " : string.Empty) + (span.IsDurationKnown ? DurationText.Humanize(span.Duration) : span.Duration == TimeSpan.Zero ? "one record" : $"≥ {DurationText.Humanize(span.Duration)}") +
                         (span.IsBottleneck ? "  ◆ bottleneck" : string.Empty), 11, Muted);
        var x = bar.Right + 5 + label.Width <= ActualWidth ? bar.Right + 5 : bar.Left - label.Width - 5;
        if (x >= 0)
        {
            context.DrawText(label, new Point(x, 3));
        }
        else if (bar.Width > label.Width + 8)
        {
            context.DrawRectangle(Surface, null, new Rect(bar.X + 3, 5, label.Width + 4, 12));
            context.DrawText(label, new Point(bar.X + 5, 3));
        }

        context.Pop();
        if (CursorTime is { } cursor && cursor >= From && cursor <= To)
        {
            context.DrawLine(Pen(Accent, 1.5), new Point(X(cursor), 0), new Point(X(cursor), ActualHeight));
        }
    }
}

/// <summary>Time scale above the bars. The wheel zooms, dragging moves the visible range, a double click shows everything.</summary>
public sealed class TimeRuler : ChartElement
{
    public static readonly DependencyProperty FromProperty = Register<TimeRuler, DateTimeOffset>(nameof(From), default, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);
    public static readonly DependencyProperty ToProperty = Register<TimeRuler, DateTimeOffset>(nameof(To), default, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);
    public static readonly DependencyProperty StartProperty = Register<TimeRuler, DateTimeOffset>(nameof(Start), default);
    public static readonly DependencyProperty EndProperty = Register<TimeRuler, DateTimeOffset>(nameof(End), default);

    private double? _drag;

    public TimeRuler()
    {
        Height = 24;
        Cursor = Cursors.SizeWE;
        ToolTip = "Mouse wheel: zoom · drag: move · double click: whole trace";
    }

    public DateTimeOffset From { get => (DateTimeOffset)GetValue(FromProperty); set => SetValue(FromProperty, value); }

    public DateTimeOffset To { get => (DateTimeOffset)GetValue(ToProperty); set => SetValue(ToProperty, value); }

    /// <summary>The whole range; labels count from here.</summary>
    public DateTimeOffset Start { get => (DateTimeOffset)GetValue(StartProperty); set => SetValue(StartProperty, value); }

    public DateTimeOffset End { get => (DateTimeOffset)GetValue(EndProperty); set => SetValue(EndProperty, value); }

    protected override void OnRender(DrawingContext context)
    {
        DrawSurface(context);
        if (To <= From || ActualWidth < 40)
        {
            return;
        }

        var range = (To - From).TotalMilliseconds;
        var step = NiceStep(range / Math.Max(1, ActualWidth / 90));
        var offset = (From - Start).TotalMilliseconds;
        for (var t = Math.Ceiling(offset / step) * step; t <= offset + range; t += step)
        {
            var x = (t - offset) / range * ActualWidth;
            context.DrawLine(Pen(Line), new Point(x, 17), new Point(x, 24));
            var label = Text("+" + DurationText.Humanize(TimeSpan.FromMilliseconds(Math.Max(0, t))), 11, Muted);
            if (x + label.Width < ActualWidth)
            {
                context.DrawText(label, new Point(x, 2));
            }
        }
    }

    internal static double NiceStep(double raw)
    {
        var power = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(raw, 1e-3))));
        return (raw / power) switch { <= 1 => 1, <= 2 => 2, <= 5 => 5, _ => 10 } * power;
    }

    internal override bool UsesWheel => true;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var range = To - From;
        var at = Math.Clamp(e.GetPosition(this).X / Math.Max(1, ActualWidth), 0, 1);
        var next = range * (e.Delta > 0 ? 0.8 : 1.25);
        next = TimeSpan.FromTicks(Math.Clamp(next.Ticks, TimeSpan.TicksPerMicrosecond * 10, Math.Max(TimeSpan.TicksPerMicrosecond * 10, (End - Start).Ticks)));
        Show(From + (range * at) - (next * at), next);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            Show(Start, End - Start);
            return;
        }

        _drag = e.GetPosition(this).X;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag is { } from && ActualWidth > 0)
        {
            var x = e.GetPosition(this).X;
            Show(From - ((To - From) * ((x - from) / ActualWidth)), To - From);
            _drag = x;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        _drag = null;
        ReleaseMouseCapture();
    }

    private void Show(DateTimeOffset from, TimeSpan range)
    {
        from = from < Start ? Start : from + range > End ? End - range : from;
        SetCurrentValue(FromProperty, from);
        SetCurrentValue(ToProperty, from + range);
    }
}
