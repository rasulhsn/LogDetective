using System.Windows;
using System.Windows.Controls;

namespace LogDetective.Desktop.Controls;

/// <summary>
/// Puts its children into as many equal columns as fit, each child below the shortest column so far. A narrow window or a
/// high scaling then leads to fewer columns instead of clipped content.
/// </summary>
public sealed class ColumnsPanel : Panel
{
    public static readonly DependencyProperty ColumnWidthProperty = DependencyProperty.Register(
        nameof(ColumnWidth), typeof(double), typeof(ColumnsPanel), new FrameworkPropertyMetadata(400.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns), typeof(int), typeof(ColumnsPanel), new FrameworkPropertyMetadata(2, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(ColumnsPanel), new FrameworkPropertyMetadata(10.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>The smallest width of a column.</summary>
    public double ColumnWidth { get => (double)GetValue(ColumnWidthProperty); set => SetValue(ColumnWidthProperty, value); }

    public int MaxColumns { get => (int)GetValue(MaxColumnsProperty); set => SetValue(MaxColumnsProperty, value); }

    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? ColumnWidth : availableSize.Width;
        var (_, column) = Columns(width);
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(column, double.PositiveInfinity));
        }

        return new Size(width, Place(width, null));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(finalSize.Width, (child, at) => child.Arrange(at));
        return finalSize;
    }

    private (int Count, double Width) Columns(double width)
    {
        var count = Math.Clamp((int)((width + Gap) / (ColumnWidth + Gap)), 1, Math.Max(1, MaxColumns));
        return (count, Math.Max(0, (width - ((count - 1) * Gap)) / count));
    }

    /// <returns>The height of the highest column.</returns>
    private double Place(double width, Action<UIElement, Rect>? arrange)
    {
        var (count, column) = Columns(width);
        var heights = new double[count];
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            var target = Array.IndexOf(heights, heights.Min());
            var top = heights[target] + (heights[target] > 0 ? Gap : 0);
            arrange?.Invoke(child, new Rect(target * (column + Gap), top, column, child.DesiredSize.Height));
            heights[target] = top + child.DesiredSize.Height;
        }

        return heights.Max();
    }
}
