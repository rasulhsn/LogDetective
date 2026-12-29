using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using LogDetective.Application.Clocks;
using LogDetective.Application.Fields;

namespace LogDetective.Desktop.Controls.Charts;

/// <summary>
/// The offset of every clock from its reference. The bar is the possible range, the mark is the estimate; an open end
/// means that the records give no limit. The scale is logarithmic, because milliseconds and time zones must both be seen.
/// </summary>
public sealed class ClockOffsetView : ChartElement
{
    public static readonly DependencyProperty ClocksProperty = Register<ClockOffsetView, IReadOnlyList<ClockResult>>(nameof(Clocks), [],
        FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => ((ClockOffsetView)d).Describe());
    public static readonly DependencyProperty SelectedProperty = Register<ClockOffsetView, ClockResult?>(nameof(Selected), null,
        FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);

    private const double RowHeight = 30;
    private const double AxisHeight = 26;
    private const double Linear = 1; // milliseconds around zero that are drawn evenly
    private static readonly double[] Marks = [1, 10, 100, 1_000, 10_000, 60_000, 600_000, 3_600_000, 43_200_000];

    private int _hover = -1;

    public ClockOffsetView() => Cursor = Cursors.Hand;

    public IReadOnlyList<ClockResult> Clocks { get => (IReadOnlyList<ClockResult>)GetValue(ClocksProperty); set => SetValue(ClocksProperty, value); }

    public ClockResult? Selected { get => (ClockResult?)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    private double LabelWidth => Math.Clamp(ActualWidth * 0.25, 70, 180);

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width, (Clocks.Count * RowHeight) + AxisHeight);

    protected override void OnRender(DrawingContext context)
    {
        DrawSurface(context);
        if (Clocks.Count == 0 || ActualWidth < 160)
        {
            return;
        }

        var limit = Clocks.SelectMany(c => new[] { c.Lower, c.Upper, c.Estimate }).Max(v => v is { } t ? Math.Abs(t.TotalMilliseconds) : 0);
        limit = Marks.FirstOrDefault(m => m >= limit, Math.Max(limit, Marks[^1]));
        double left = LabelWidth + 8, right = ActualWidth - 14, middle = (left + right) / 2;
        double X(double ms) => middle + (Math.Sign(ms) * Math.Log10(1 + (Math.Min(Math.Abs(ms), limit) / Linear)) / Math.Log10(1 + (limit / Linear)) * (right - left) / 2);

        var bottom = Clocks.Count * RowHeight;
        var lastLabel = double.NegativeInfinity;
        foreach (var mark in Marks.Where(m => m <= limit).SelectMany(m => new[] { -m, m }).Append(0).Order())
        {
            var x = X(mark);
            context.DrawLine(Pen(Line, mark == 0 ? 1.5 : 1, dashed: mark != 0), new Point(x, 0), new Point(x, bottom + 4));
            var label = Text(mark == 0 ? "0" : DurationText.HumanizeSigned(TimeSpan.FromMilliseconds(mark)).Replace("m 0s", " min").Replace("h 0m", " h"), 11, Muted);
            if (x - (label.Width / 2) > lastLabel + 8 && x + (label.Width / 2) < ActualWidth)
            {
                context.DrawText(label, new Point(x - (label.Width / 2), bottom + 7));
                lastLabel = x + (label.Width / 2);
            }
        }

        for (var i = 0; i < Clocks.Count; i++)
        {
            var clock = Clocks[i];
            var y = i * RowHeight;
            if (clock == Selected || i == _hover)
            {
                context.DrawRectangle(clock == Selected ? Selection : Hover, null, new Rect(0, y + 1, ActualWidth, RowHeight - 2));
            }

            context.DrawText(Text(clock.Origin, 12, Foreground, clock.IsReference, LabelWidth), new Point(6, y + 7));
            var center = y + (RowHeight / 2);
            if (clock.IsReference)
            {
                Diamond(context, new Point(middle, center), Accent);
                context.DrawText(Text("reference", 11, Muted), new Point(middle + 10, y + 8));
                continue;
            }

            if (clock.Lower is null && clock.Upper is null)
            {
                context.DrawText(Text("unknown", 11, Muted), new Point(middle + 10, y + 8));
                continue;
            }

            var color = !clock.IsOffsetCertain ? Muted : clock.Evidence >= ClockEvidence.Moderate ? Warning : Series(0);
            var from = clock.Lower is { } l ? X(l.TotalMilliseconds) : left;
            var to = clock.Upper is { } u ? X(u.TotalMilliseconds) : right;
            context.DrawRoundedRectangle(Fade(color, 0.35), null, new Rect(from, center - 4, Math.Max(3, to - from), 8), 3, 3);
            End(clock.Lower is not null, from, -1);
            End(clock.Upper is not null, to, 1);
            if (clock.Estimate is { } estimate)
            {
                context.DrawEllipse(color, Pen(Surface, 2), new Point(X(estimate.TotalMilliseconds), center), 5.5, 5.5);
            }

            // A closed end is a limit, an arrow means that the range goes on.
            void End(bool isLimit, double x, int direction)
            {
                if (isLimit)
                {
                    context.DrawLine(Pen(color, 2), new Point(x, center - 7), new Point(x, center + 7));
                }
                else
                {
                    context.DrawLine(Pen(color, 2), new Point(x, center), new Point(x - (direction * 6), center - 5));
                    context.DrawLine(Pen(color, 2), new Point(x, center), new Point(x - (direction * 6), center + 5));
                }
            }
        }

        if (IsKeyboardFocused)
        {
            context.DrawRectangle(null, Pen(Accent, 1.5), new Rect(1, 1, ActualWidth - 2, ActualHeight - 2));
        }
    }

    private static void Diamond(DrawingContext context, Point at, Brush brush)
    {
        context.PushTransform(new RotateTransform(45, at.X, at.Y));
        context.DrawRectangle(brush, null, new Rect(at.X - 4.5, at.Y - 4.5, 9, 9));
        context.Pop();
    }

    private void Describe() => AutomationProperties.SetName(this, "Offsets of the clocks: " + string.Join("; ", Clocks.Select(Summary)));

    private static string Summary(ClockResult clock) => clock.IsReference ? $"{clock.Origin}: reference" : $"{clock.Origin}: {(clock.Estimate is { } e ? DurationText.HumanizeSigned(e) : "no value")}, range {clock.Range}, evidence {clock.Evidence}";

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var row = RowAt(e.GetPosition(this));
        if (row != _hover)
        {
            _hover = row;
            ToolTip = row < 0 ? null : Summary(Clocks[row]);
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = -1;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (RowAt(e.GetPosition(this)) is >= 0 and var row)
        {
            SetCurrentValue(SelectedProperty, Clocks[row]);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var index = Selected is null ? -1 : Clocks.ToList().IndexOf(Selected);
        var next = e.Key switch { Key.Down => index + 1, Key.Up => index - 1, _ => -1 };
        if (e.Key is Key.Down or Key.Up)
        {
            if (next >= 0 && next < Clocks.Count)
            {
                SetCurrentValue(SelectedProperty, Clocks[next]);
            }

            e.Handled = true;
        }
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    private int RowAt(Point point) => (int)(point.Y / RowHeight) is var row && point.Y >= 0 && row < Clocks.Count ? row : -1;
}

/// <summary>Measured offsets over time. Rejected samples are drawn as crosses.</summary>
public sealed class ClockDriftView : ChartElement
{
    public static readonly DependencyProperty PairProperty = Register<ClockDriftView, ClockPair?>(nameof(Pair), null, changed: (d, _) => ((ClockDriftView)d).Describe());

    private const double LeftMargin = 74;
    private const double BottomMargin = 24;

    public ClockDriftView()
    {
        Focusable = false;
        MinHeight = 120;
    }

    public ClockPair? Pair { get => (ClockPair?)GetValue(PairProperty); set => SetValue(PairProperty, value); }

    private (DateTimeOffset From, double Span, double Low, double High)? Scale()
    {
        var used = Pair?.Points.Where(p => !p.IsRejected).ToList();
        if (used is not { Count: > 1 })
        {
            return null;
        }

        // Rejected samples do not stretch the scale; they are drawn at the edge.
        double low = used.Min(p => p.Offset.TotalMilliseconds), high = used.Max(p => p.Offset.TotalMilliseconds);
        var pad = Math.Max((high - low) * 0.15, 1);
        return (Pair!.Points[0].Time, Math.Max(1, (Pair.Points[^1].Time - Pair.Points[0].Time).TotalMilliseconds), low - pad, high + pad);
    }

    private Point At(ClockPoint point, (DateTimeOffset From, double Span, double Low, double High) scale) => new(
        LeftMargin + ((point.Time - scale.From).TotalMilliseconds / scale.Span * (ActualWidth - LeftMargin - 12)),
        8 + ((scale.High - Math.Clamp(point.Offset.TotalMilliseconds, scale.Low, scale.High)) / (scale.High - scale.Low) * (ActualHeight - BottomMargin - 8)));

    protected override void OnRender(DrawingContext context)
    {
        DrawSurface(context);
        if (Scale() is not { } scale || ActualWidth < 160 || ActualHeight < 80)
        {
            return;
        }

        var step = TimeRuler.NiceStep((scale.High - scale.Low) / 4);
        for (var value = Math.Ceiling(scale.Low / step) * step; value <= scale.High; value += step)
        {
            var y = 8 + ((scale.High - value) / (scale.High - scale.Low) * (ActualHeight - BottomMargin - 8));
            context.DrawLine(Pen(Line), new Point(LeftMargin, y), new Point(ActualWidth - 12, y));
            var label = Text(DurationText.HumanizeSigned(TimeSpan.FromMilliseconds(Math.Abs(value) < step / 1000 ? 0 : value)), 11, Muted, maxWidth: LeftMargin - 8);
            context.DrawText(label, new Point(LeftMargin - label.Width - 6, y - (label.Height / 2)));
        }

        var end = Text(Pair!.Points[^1].Time.ToLocalTime().ToString("HH:mm:ss"), 11, Muted);
        context.DrawText(Text(Pair.Points[0].Time.ToLocalTime().ToString("HH:mm:ss"), 11, Muted), new Point(LeftMargin, ActualHeight - 18));
        context.DrawText(end, new Point(ActualWidth - 12 - end.Width, ActualHeight - 18));
        foreach (var point in Pair.Points)
        {
            var at = At(point, scale);
            if (point.IsRejected)
            {
                context.DrawLine(Pen(Error, 1.5), new Point(at.X - 3, at.Y - 3), new Point(at.X + 3, at.Y + 3));
                context.DrawLine(Pen(Error, 1.5), new Point(at.X - 3, at.Y + 3), new Point(at.X + 3, at.Y - 3));
            }
            else
            {
                context.DrawEllipse(Series(0), null, at, 2.5, 2.5);
            }
        }

        if (Pair.StepAt is { } change)
        {
            var x = At(new ClockPoint(change, TimeSpan.Zero, false), scale).X;
            context.DrawLine(Pen(Warning, 1.5, dashed: true), new Point(x, 8), new Point(x, ActualHeight - BottomMargin));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Scale() is { } scale && Pair!.Points.MinBy(p => Math.Abs(At(p, scale).X - e.GetPosition(this).X)) is { } point)
        {
            ToolTip = $"{point.Time.ToLocalTime():HH:mm:ss.fff}: {DurationText.HumanizeSigned(point.Offset)}{(point.IsRejected ? " (rejected)" : string.Empty)}";
        }
    }

    private void Describe() => AutomationProperties.SetName(this, Pair is null ? "No offsets over time" : $"Offset of {Pair.To} from {Pair.From} over time, {Pair.Points.Count} samples. {Pair.Calculation}");
}

/// <summary>One transaction twice per clock: records at their original time (outline) and at the corrected time (filled).</summary>
public sealed class ClockComparisonView : ChartElement
{
    public static readonly DependencyProperty ComparisonProperty = Register<ClockComparisonView, ClockComparison>(nameof(Comparison), ClockComparison.Empty,
        FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => ((ClockComparisonView)d).Describe());

    private const double LaneHeight = 52;
    private const double RulerHeight = 24;

    public ClockComparisonView() => Focusable = false;

    public ClockComparison Comparison { get => (ClockComparison)GetValue(ComparisonProperty); set => SetValue(ComparisonProperty, value); }

    private double LabelWidth => Math.Clamp(ActualWidth * 0.2, 70, 160);

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width, (Comparison.Lanes.Count * LaneHeight) + RulerHeight);

    private double X(DateTimeOffset time) =>
        LabelWidth + 12 + ((time - Comparison.Start).TotalMilliseconds / Math.Max(1, (Comparison.End - Comparison.Start).TotalMilliseconds) * (ActualWidth - LabelWidth - 28));

    protected override void OnRender(DrawingContext context)
    {
        DrawSurface(context);
        if (Comparison.Lanes.Count == 0 || ActualWidth < 160)
        {
            return;
        }

        var range = Math.Max(1, (Comparison.End - Comparison.Start).TotalMilliseconds);
        var step = TimeRuler.NiceStep(range / Math.Max(1, (ActualWidth - LabelWidth) / 90));
        for (var t = 0d; t <= range; t += step)
        {
            var x = X(Comparison.Start.AddMilliseconds(t));
            context.DrawLine(Pen(Line), new Point(x, RulerHeight - 6), new Point(x, ActualHeight));
            var label = Text("+" + DurationText.Humanize(TimeSpan.FromMilliseconds(t)), 11, Muted);
            if (x + label.Width < ActualWidth)
            {
                context.DrawText(label, new Point(x + 2, 2));
            }
        }

        for (var i = 0; i < Comparison.Lanes.Count; i++)
        {
            var lane = Comparison.Lanes[i];
            var top = RulerHeight + (i * LaneHeight);
            context.DrawLine(Pen(Line), new Point(0, top), new Point(ActualWidth, top));
            context.DrawText(Text(lane.Origin, 12, Foreground, bold: true, maxWidth: LabelWidth), new Point(6, top + 8));
            context.DrawText(Text(lane.Correction == TimeSpan.Zero ? "not corrected" : DurationText.HumanizeSigned(lane.Correction), 11, Muted, maxWidth: LabelWidth), new Point(6, top + 26));
            var color = Series(i);
            foreach (var item in lane.Events)
            {
                var original = new Point(X(item.Original), top + 15);
                var corrected = new Point(X(item.Corrected), top + 37);
                context.DrawLine(Pen(Fade(color, 0.5)), original, corrected);
                context.DrawEllipse(Surface, Pen(color, 1.5), original, 4, 4);
                context.DrawEllipse(color, null, corrected, 4, 4);
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        var row = (int)((at.Y - RulerHeight) / LaneHeight);
        ToolTip = at.Y >= RulerHeight && row < Comparison.Lanes.Count && Comparison.Lanes[row].Events.MinBy(i => Math.Min(Math.Abs(X(i.Original) - at.X), Math.Abs(X(i.Corrected) - at.X))) is { } item
            ? $"{item.Entry.Body.Split('\n')[0]}\nOriginal: {item.Original.ToLocalTime():HH:mm:ss.fff}\nCorrected: {item.Corrected.ToLocalTime():HH:mm:ss.fff}"
            : null;
    }

    private void Describe() => AutomationProperties.SetName(this, "Original and corrected times: " +
        string.Join("; ", Comparison.Lanes.Select(l => $"{l.Origin}, {l.Events.Count} records, {(l.Correction == TimeSpan.Zero ? "not corrected" : "moved by " + DurationText.HumanizeSigned(l.Correction))}")));
}
