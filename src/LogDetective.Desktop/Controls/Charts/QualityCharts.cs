using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using LogDetective.Desktop.ViewModels;

namespace LogDetective.Desktop.Controls.Charts;

/// <param name="Value">Length of the bar. Null: there is no value, which is not the same as zero.</param>
/// <param name="Text">Written at the end of the bar.</param>
public sealed record BarItem(string Name, double? Value, string Text)
{
    /// <summary>What the bar stands for, handed to the command.</summary>
    public object? Key { get; init; }

    public string? Detail { get; init; }

    /// <summary>Drawn as a symbol with its own shape when the view shows states.</summary>
    public StatusKind Kind { get; init; }

    public override string ToString() => $"{Name}: {Text}{(Detail is null ? string.Empty : $", {Detail}")}";
}

/// <summary>A chart of rows that can be chosen with the mouse and with the keyboard.</summary>
public abstract class RowChart : ChartElement
{
    public static readonly DependencyProperty CommandProperty = Register<RowChart, ICommand?>(nameof(Command), null);

    private int _hover = -1;

    /// <summary>Called with the row that was clicked, or chosen with Enter.</summary>
    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    protected abstract int RowCount { get; }

    protected virtual double RowHeight => 27;

    protected virtual double Top => 0;

    protected int Current { get; private set; } = -1;

    protected double LabelWidth => Math.Clamp(ActualWidth * 0.32, 60, 190);

    protected abstract object KeyOf(int row);

    protected abstract string Describe(int row);

    protected void DescribeAll(string title) =>
        AutomationProperties.SetName(this, RowCount == 0 ? title + ": empty" : $"{title}: {string.Join("; ", Enumerable.Range(0, RowCount).Select(Describe))}");

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 320 : availableSize.Width, Top + (RowCount * RowHeight) + 2);

    protected void DrawRowBackground(DrawingContext context, int row)
    {
        if (Command is not null && (row == _hover || (row == Current && IsKeyboardFocused)))
        {
            context.DrawRoundedRectangle(Hover, null, new Rect(0, Top + (row * RowHeight) + 1, ActualWidth, RowHeight - 2), 4, 4);
        }
    }

    protected void DrawFocus(DrawingContext context)
    {
        if (IsKeyboardFocused)
        {
            context.DrawRoundedRectangle(null, Pen(Accent, 1.5), new Rect(1, 1, Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2)), 4, 4);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var row = RowAt(e.GetPosition(this));
        if (row != _hover)
        {
            _hover = row;
            ToolTip = row < 0 ? null : Describe(row);
            Cursor = row >= 0 && Command is not null ? Cursors.Hand : null;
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
        Choose(RowAt(e.GetPosition(this)));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down or Key.Up when RowCount > 0:
                Current = Math.Clamp(Current + (e.Key == Key.Down ? 1 : -1), 0, RowCount - 1);
                AutomationProperties.SetHelpText(this, Describe(Current));
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Enter or Key.Space:
                Choose(Current);
                e.Handled = true;
                break;
        }
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    private void Choose(int row)
    {
        if (row >= 0 && row < RowCount)
        {
            Current = row;
            if (Command?.CanExecute(KeyOf(row)) == true)
            {
                Command.Execute(KeyOf(row));
            }

            InvalidateVisual();
        }
    }

    private int RowAt(Point at) => at.Y >= Top && (int)((at.Y - Top) / RowHeight) is var row && row < RowCount ? row : -1;
}

/// <summary>Named horizontal bars from zero on, all in one colour: the length says how much, the text says it exactly.</summary>
public sealed class BarListView : RowChart
{
    public static readonly DependencyProperty ItemsProperty = Register<BarListView, IReadOnlyList<BarItem>>(nameof(Items), [],
        FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => ((BarListView)d).Describe());
    public static readonly DependencyProperty TitleProperty = Register<BarListView, string>(nameof(Title), "Bars", changed: (d, _) => ((BarListView)d).Describe());
    public static readonly DependencyProperty MaximumProperty = Register<BarListView, double>(nameof(Maximum), 0);
    public static readonly DependencyProperty ShowsKindProperty = Register<BarListView, bool>(nameof(ShowsKind), false);

    public IReadOnlyList<BarItem> Items { get => (IReadOnlyList<BarItem>)GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }

    /// <summary>What the bars show, for screen readers.</summary>
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    /// <summary>Value of a full bar. Zero: the largest value.</summary>
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    /// <summary>Puts a symbol for the state in front of the name.</summary>
    public bool ShowsKind { get => (bool)GetValue(ShowsKindProperty); set => SetValue(ShowsKindProperty, value); }

    protected override int RowCount => Items.Count;

    protected override object KeyOf(int row) => Items[row].Key ?? Items[row];

    protected override string Describe(int row) => Items[row].ToString();

    private void Describe() => DescribeAll(Title);

    protected override void OnRender(DrawingContext context)
    {
        context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Items.Count == 0 || ActualWidth < 120)
        {
            return;
        }

        var texts = Items.Select(i => Text(i.Text, 12, i.Value is null ? Muted : Foreground)).ToList();
        // As wide as the longest name, but the bars keep at least half of the space.
        var labelWidth = Math.Clamp(Items.Max(i => Text(i.Name, 12.5, Foreground).Width) + 10, 60, Math.Max(60, ActualWidth * 0.42));
        var left = labelWidth + (ShowsKind ? 18 : 0) + 8;
        var width = Math.Max(10, ActualWidth - left - texts.Max(t => t.Width) - 14);
        var maximum = Maximum > 0 ? Maximum : Items.Max(i => i.Value ?? 0);
        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            var y = Top + (i * RowHeight);
            var middle = y + (RowHeight / 2);
            DrawRowBackground(context, i);
            if (ShowsKind)
            {
                StateMark.Draw(context, new Point(10, middle), item.Kind, item.Kind switch { StatusKind.Error => Error, StatusKind.Warning => Warning, StatusKind.Success => Success, _ => Muted }, Surface);
            }

            var name = Text(item.Name, 12.5, Foreground, maxWidth: labelWidth - 6);
            context.DrawText(name, new Point((ShowsKind ? 18 : 0) + 4, middle - (name.Height / 2)));
            context.DrawRoundedRectangle(Fade(Muted, 0.16), null, new Rect(left, middle - 4, width, 8), 3, 3);
            var end = left;
            if (item.Value is { } value && maximum > 0 && value > 0)
            {
                end = left + Math.Clamp(value / maximum * width, 2, width);
                context.DrawRoundedRectangle(Accent, null, new Rect(left, middle - 4, end - left, 8), 3, 3);
            }

            context.DrawText(texts[i], new Point(left + width + 8, middle - (texts[i].Height / 2)));
        }

        DrawFocus(context);
    }
}

/// <summary>States as shapes, so that they can be told apart without colour.</summary>
internal static class StateMark
{
    public static void Draw(DrawingContext context, Point at, StatusKind kind, Brush brush, Brush surface)
    {
        switch (kind)
        {
            case StatusKind.Error:
                context.DrawEllipse(brush, null, at, 5, 5);
                context.DrawLine(new Pen(surface, 1.6), new Point(at.X - 2, at.Y - 2), new Point(at.X + 2, at.Y + 2));
                context.DrawLine(new Pen(surface, 1.6), new Point(at.X + 2, at.Y - 2), new Point(at.X - 2, at.Y + 2));
                break;
            case StatusKind.Warning:
                var triangle = new StreamGeometry();
                using (var g = triangle.Open())
                {
                    g.BeginFigure(new Point(at.X, at.Y - 5), true, true);
                    g.LineTo(new Point(at.X + 5.5, at.Y + 4.5), true, true);
                    g.LineTo(new Point(at.X - 5.5, at.Y + 4.5), true, true);
                }

                context.DrawGeometry(brush, null, triangle);
                break;
            case StatusKind.Success:
                context.DrawLine(new Pen(brush, 2), new Point(at.X - 4, at.Y), new Point(at.X - 1, at.Y + 3.5));
                context.DrawLine(new Pen(brush, 2), new Point(at.X - 1, at.Y + 3.5), new Point(at.X + 4.5, at.Y - 3.5));
                break;
            default:
                context.DrawEllipse(null, new Pen(brush, 1.5), at, 4, 4);
                break;
        }
    }
}

public sealed record ChangeItem(string Name, double? Before, double? After, string Text);

/// <summary>Two values per row on one scale from 0 to 100: a ring for the first, a dot for the second.</summary>
public sealed class ChangeView : RowChart
{
    public static readonly DependencyProperty ItemsProperty = Register<ChangeView, IReadOnlyList<ChangeItem>>(nameof(Items), [],
        FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => ((ChangeView)d).DescribeAll("Points of each category in both results"));

    private const double AxisHeight = 20;

    public IReadOnlyList<ChangeItem> Items { get => (IReadOnlyList<ChangeItem>)GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }

    protected override int RowCount => Items.Count;

    protected override double Top => AxisHeight;

    protected override object KeyOf(int row) => Items[row];

    protected override string Describe(int row) => $"{Items[row].Name}: {Items[row].Text}";

    protected override void OnRender(DrawingContext context)
    {
        context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Items.Count == 0 || ActualWidth < 200)
        {
            return;
        }

        var texts = Items.Select(i => Text(i.Text, 12, Foreground)).ToList();
        var left = LabelWidth + 14;
        var right = Math.Max(left + 40, ActualWidth - texts.Max(t => t.Width) - 16);
        double X(double value) => left + (value / 100 * (right - left));
        foreach (var mark in new[] { 0.0, 50, 100 })
        {
            context.DrawLine(Pen(Line), new Point(X(mark), AxisHeight - 3), new Point(X(mark), ActualHeight - 2));
            var label = Text(mark.ToString("0"), 11, Muted);
            context.DrawText(label, new Point(X(mark) - (label.Width / 2), 0));
        }

        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            var middle = Top + (i * RowHeight) + (RowHeight / 2);
            DrawRowBackground(context, i);
            var name = Text(item.Name, 12.5, Foreground, maxWidth: LabelWidth);
            context.DrawText(name, new Point(4, middle - (name.Height / 2)));
            if (item is { Before: { } a, After: { } b })
            {
                context.DrawLine(Pen(Accent, 2), new Point(X(a), middle), new Point(X(b), middle));
            }

            if (item.Before is { } before)
            {
                context.DrawEllipse(Surface, Pen(Accent, 2), new Point(X(before), middle), 5, 5);
            }

            if (item.After is { } after)
            {
                context.DrawEllipse(Accent, Pen(Surface, 1.5), new Point(X(after), middle), 5.5, 5.5);
            }

            context.DrawText(texts[i], new Point(right + 12, middle - (texts[i].Height / 2)));
        }

        DrawFocus(context);
    }
}

/// <param name="Values">One score per column. Null: nothing could be judged.</param>
/// <param name="Tips">One explanation per column.</param>
public sealed record HeatRow(string Name, IReadOnlyList<double?> Values, IReadOnlyList<string> Tips);

/// <param name="Column">-1 for the name of the row.</param>
public sealed record HeatCell(int Row, int Column);

/// <summary>
/// Scores of several services in several categories. The stronger the colour, the more points are missing; the score itself is
/// written in every cell.
/// </summary>
public sealed class HeatmapView : ChartElement
{
    public static readonly DependencyProperty RowsProperty = Register<HeatmapView, IReadOnlyList<HeatRow>>(nameof(Rows), [],
        FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => ((HeatmapView)d).Describe());
    public static readonly DependencyProperty ColumnsProperty = Register<HeatmapView, IReadOnlyList<string>>(nameof(Columns), [], changed: (d, _) => ((HeatmapView)d).Describe());
    public static readonly DependencyProperty SelectedProperty = Register<HeatmapView, HeatCell?>(nameof(Selected), null,
        FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);
    public static readonly DependencyProperty CommandProperty = Register<HeatmapView, ICommand?>(nameof(Command), null);

    private const double RowHeight = 30;
    private const double HeaderHeight = 40;
    private double _nameWidth;
    private HeatCell? _hover;

    public HeatmapView() => Cursor = Cursors.Hand;

    public IReadOnlyList<HeatRow> Rows { get => (IReadOnlyList<HeatRow>)GetValue(RowsProperty); set => SetValue(RowsProperty, value); }

    public IReadOnlyList<string> Columns { get => (IReadOnlyList<string>)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }

    public HeatCell? Selected { get => (HeatCell?)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    /// <summary>Called with the cell after a double click or Enter.</summary>
    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    /// <summary>As wide as the longest name, but the cells keep most of the space.</summary>
    private double LabelWidth => Math.Clamp(_nameWidth + 16, 70, Math.Max(70, Math.Min(200, ActualWidth * 0.25)));

    private double CellWidth => Columns.Count == 0 ? 0 : (ActualWidth - LabelWidth) / Columns.Count;

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 700 : availableSize.Width, HeaderHeight + (Rows.Count * RowHeight) + 4);

    protected override void OnRender(DrawingContext context)
    {
        context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        _nameWidth = Rows.Count == 0 ? 0 : Rows.Max(r => Text(r.Name, 12.5, Foreground).Width);
        if (Rows.Count == 0 || Columns.Count == 0 || CellWidth < 20)
        {
            return;
        }

        for (var c = 0; c < Columns.Count; c++)
        {
            var header = Text(Columns[c], 11, Muted, maxWidth: CellWidth - 6);
            header.MaxLineCount = 2;
            header.TextAlignment = TextAlignment.Center;
            context.DrawText(header, new Point(LabelWidth + (c * CellWidth) + 3, HeaderHeight - header.Height - 4));
        }

        for (var r = 0; r < Rows.Count; r++)
        {
            var y = HeaderHeight + (r * RowHeight);
            if (Selected is { Column: -1 } own && own.Row == r)
            {
                context.DrawRoundedRectangle(Selection, null, new Rect(0, y + 1, LabelWidth - 3, RowHeight - 2), 4, 4);
            }

            var name = Text(Rows[r].Name, 12.5, Foreground, maxWidth: LabelWidth - 12);
            context.DrawText(name, new Point(6, y + ((RowHeight - name.Height) / 2)));
            for (var c = 0; c < Columns.Count; c++)
            {
                var cell = new Rect(LabelWidth + (c * CellWidth) + 1, y + 1, CellWidth - 2, RowHeight - 2);
                var value = c < Rows[r].Values.Count ? Rows[r].Values[c] : null;
                var fill = value is { } v ? Fade(Series(1), 0.05 + (Math.Clamp(100 - v, 0, 100) / 100 * 0.6)) : null;
                context.DrawRoundedRectangle(fill, value is null ? Pen(Line, 1, dashed: true) : null, cell, 3, 3);
                var text = Text(value is { } s ? Math.Round(s).ToString("0") : "—", 12, value is null ? Muted : Foreground, bold: c == 0);
                context.DrawText(text, new Point(cell.X + ((cell.Width - text.Width) / 2), cell.Y + ((cell.Height - text.Height) / 2)));
                var at = new HeatCell(r, c);
                if (at == Selected || at == _hover)
                {
                    context.DrawRoundedRectangle(null, Pen(at == Selected ? Accent : Muted, at == Selected ? 2 : 1), cell, 3, 3);
                }
            }
        }

        if (IsKeyboardFocused)
        {
            context.DrawRoundedRectangle(null, Pen(Accent, 1), new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1), 4, 4);
        }
    }

    private void Describe() => AutomationProperties.SetName(this, "Scores by service and category: " + string.Join("; ",
        Rows.Select(r => $"{r.Name}: {string.Join(", ", Columns.Zip(r.Values, (c, v) => $"{c} {(v is { } s ? Math.Round(s).ToString("0") : "not judged")}"))}")));

    private string? TipOf(HeatCell? cell) => cell is null ? null
        : cell.Column < 0 ? Rows[cell.Row].Name
        : cell.Column < Rows[cell.Row].Tips.Count ? $"{Rows[cell.Row].Name}, {Columns[cell.Column]}{Environment.NewLine}{Rows[cell.Row].Tips[cell.Column]}" : null;

    private HeatCell? CellAt(Point at)
    {
        var row = (int)((at.Y - HeaderHeight) / RowHeight);
        return at.Y < HeaderHeight || row >= Rows.Count || CellWidth <= 0 ? null : new HeatCell(row, at.X < LabelWidth ? -1 : Math.Min(Columns.Count - 1, (int)((at.X - LabelWidth) / CellWidth)));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var cell = CellAt(e.GetPosition(this));
        if (cell != _hover)
        {
            _hover = cell;
            ToolTip = TipOf(cell);
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (CellAt(e.GetPosition(this)) is { } cell)
        {
            SetCurrentValue(SelectedProperty, cell);
            if (e.ClickCount == 2)
            {
                Run();
            }
        }

        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var (row, column) = Selected is { } s ? (s.Row, s.Column) : (0, -1);
        (int, int)? next = e.Key switch
        {
            Key.Down => (row + 1, column), Key.Up => (row - 1, column), Key.Right => (row, column + 1), Key.Left => (row, column - 1), _ => null,
        };
        if (next is var (r, c) && Rows.Count > 0)
        {
            SetCurrentValue(SelectedProperty, new HeatCell(Math.Clamp(r, 0, Rows.Count - 1), Math.Clamp(c, -1, Columns.Count - 1)));
            AutomationProperties.SetHelpText(this, TipOf(Selected) ?? string.Empty);
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Space)
        {
            Run();
            e.Handled = true;
        }
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    private void Run()
    {
        if (Selected is { } cell && Command?.CanExecute(cell) == true)
        {
            Command.Execute(cell);
        }
    }
}
