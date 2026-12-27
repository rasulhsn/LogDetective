using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LogDetective.Application.Fields;
using LogDetective.Application.Visualization;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;

namespace LogDetective.Desktop.Controls.Charts;

/// <summary>Draws a <see cref="SequenceDiagram"/>. Used twice: once for the names, which stay visible, and once for the messages.</summary>
public sealed class SequenceDiagramView : ChartElement
{
    private const double RowHeight = 34;
    private const double HeaderHeight = 34;
    private const double Margins = 20;

    public static readonly DependencyProperty DiagramProperty = Register<SequenceDiagramView, SequenceDiagram?>(
        nameof(Diagram), null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender);
    public static readonly DependencyProperty IsHeaderProperty = Register<SequenceDiagramView, bool>(nameof(IsHeader), false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender);
    public static readonly DependencyProperty SelectedEntryProperty = Register<SequenceDiagramView, LogEntry?>(
        nameof(SelectedEntry), null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);
    public static readonly DependencyProperty CursorTimeProperty = Register<SequenceDiagramView, DateTimeOffset?>(nameof(CursorTime), null);

    public SequenceDiagram? Diagram { get => (SequenceDiagram?)GetValue(DiagramProperty); set => SetValue(DiagramProperty, value); }

    public bool IsHeader { get => (bool)GetValue(IsHeaderProperty); set => SetValue(IsHeaderProperty, value); }

    public LogEntry? SelectedEntry { get => (LogEntry?)GetValue(SelectedEntryProperty); set => SetValue(SelectedEntryProperty, value); }

    public DateTimeOffset? CursorTime { get => (DateTimeOffset?)GetValue(CursorTimeProperty); set => SetValue(CursorTimeProperty, value); }

    private double Lane => Diagram is { Participants.Count: > 0 } d ? Math.Max(170, (ActualWidth - (2 * Margins)) / d.Participants.Count) : 170;

    protected override Size MeasureOverride(Size available)
    {
        var width = (2 * Margins) + (170 * (Diagram?.Participants.Count ?? 0));
        return new Size(double.IsInfinity(available.Width) ? width : Math.Max(width, available.Width), IsHeader ? HeaderHeight : (RowHeight * (Diagram?.Messages.Count ?? 0)) + 12);
    }

    protected override void OnRender(DrawingContext context)
    {
        DrawSurface(context);
        if (Diagram is not { } diagram)
        {
            return;
        }

        var lane = Lane;
        double X(int participant) => Margins + (lane * (participant + 0.5));
        if (IsHeader)
        {
            for (var i = 0; i < diagram.Participants.Count; i++)
            {
                var name = Text(diagram.Participants[i], 12, Foreground, bold: true, maxWidth: lane - 30);
                var box = new Rect(X(i) - (name.Width / 2) - 10, 4, name.Width + 20, 25);
                context.DrawRoundedRectangle(Hover, Pen(Line), box, 4, 4);
                context.DrawText(name, new Point(box.X + 10, 8));
            }

            return;
        }

        for (var i = 0; i < diagram.Participants.Count; i++)
        {
            context.DrawLine(Pen(Line, 1, dashed: true), new Point(X(i), 0), new Point(X(i), ActualHeight));
        }

        for (var i = 0; i < diagram.Messages.Count; i++)
        {
            Draw(context, diagram.Messages[i], (i * RowHeight) + 22, X);
        }
    }

    private void Draw(DrawingContext context, DiagramMessage message, double y, Func<int, double> x)
    {
        if (SelectedEntry is not null && ReferenceEquals(message.Entry, SelectedEntry))
        {
            context.DrawRectangle(Selection, null, new Rect(0, y - 19, ActualWidth, RowHeight - 1));
        }

        context.PushOpacity(CursorTime is { } now && message.Time > now ? 0.25 : 1);
        var inferred = message.Certainty != RelationshipKind.Confirmed;
        var color = message.HasError ? Error : inferred ? Muted : message.Kind == DiagramMessageKind.Return ? Muted : Accent;
        var text = message.Text.Length == 0 ? "return" : message.Text;
        text = (message.HasError ? "✕ " : string.Empty) + text + (message.Attempt > 1 ? $"  (attempt {message.Attempt})" : string.Empty) +
               (message.Duration is { } d ? $"  {DurationText.Humanize(d)}" : string.Empty);
        var from = x(message.From);
        var to = x(message.To);
        if (message.ParallelGroup is not null)
        {
            context.DrawRectangle(Fade(Accent, 0.5), null, new Rect(4, y - 19, 3, RowHeight - 1));
        }

        if (message.From == message.To)
        {
            context.DrawRoundedRectangle(color, null, new Rect(from - 4, y - 8, 8, 14), 2, 2);
            context.DrawText(Text(text, 11.5, Foreground, maxWidth: Math.Max(60, ActualWidth - from - 20)), new Point(from + 10, y - 10));
        }
        else
        {
            var direction = Math.Sign(to - from);
            var end = to - (direction * 2);
            context.DrawLine(Pen(color, 1.5, dashed: inferred || message.Kind == DiagramMessageKind.Return), new Point(from, y), new Point(end, y));

            // Filled head: the caller waits. Open head: it does not, or nobody knows.
            var head = new StreamGeometry();
            using (var g = head.Open())
            {
                var filled = message.Kind == DiagramMessageKind.Synchronous;
                g.BeginFigure(new Point(end - (direction * 8), y - 4), filled, filled);
                g.LineTo(new Point(end, y), true, false);
                g.LineTo(new Point(end - (direction * 8), y + 4), true, false);
            }

            context.DrawGeometry(color, Pen(color, 1.5), head);
            context.DrawText(Text(text, 11.5, Foreground, maxWidth: Math.Abs(to - from) - 16), new Point(Math.Min(from, to) + 8, y - 17));
        }

        context.Pop();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (RowAt(e.GetPosition(this)) is { Entry: { } entry })
        {
            SetCurrentValue(SelectedEntryProperty, entry);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var message = RowAt(e.GetPosition(this));
        var tip = message is null ? null
            : $"{message.Time.ToLocalTime():HH:mm:ss.fff}  {Diagram!.Participants[message.From]} → {Diagram.Participants[message.To]}\n{message.Text}\n{Describe(message)}";
        if (!Equals(ToolTip, tip))
        {
            ToolTip = tip;
        }
    }

    private DiagramMessage? RowAt(Point point) =>
        !IsHeader && Diagram is { } d && (int)((point.Y - 3) / RowHeight) is var row && point.Y >= 3 && row < d.Messages.Count ? d.Messages[row] : null;

    private static string Describe(DiagramMessage message) => message.Certainty switch
    {
        RelationshipKind.Inferred => "Inferred from the order of the records",
        RelationshipKind.Unknown => "The caller is not in the loaded records",
        _ => message.Kind switch
        {
            DiagramMessageKind.Synchronous => "Confirmed; the caller waited",
            DiagramMessageKind.Asynchronous => "Confirmed; the call outlived the caller",
            DiagramMessageKind.Call => "Confirmed; it is not known whether the caller waited",
            _ => "Confirmed",
        },
    };
}
