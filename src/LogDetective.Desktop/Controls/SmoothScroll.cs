using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LogDetective.Desktop.Controls.Charts;

namespace LogDetective.Desktop.Controls;

/// <summary>
/// Mouse wheel scrolling that glides instead of jumping. The innermost area under the mouse that can still move is
/// scrolled, so a short list inside a longer panel does not stop the wheel. Shift scrolls sideways.
/// </summary>
public static class SmoothScroll
{
    private const double PixelsPerLine = 24;
    private const int Notch = Mouse.MouseWheelDeltaForOneLine;

    private static readonly DependencyProperty VerticalProperty = Offset("Vertical", (viewer, value) => viewer.ScrollToVerticalOffset(value));
    private static readonly DependencyProperty HorizontalProperty = Offset("Horizontal", (viewer, value) => viewer.ScrollToHorizontalOffset(value));

    /// <summary>Where a running movement ends.</summary>
    private static readonly DependencyProperty TargetProperty = DependencyProperty.RegisterAttached("Target", typeof(double?), typeof(SmoothScroll));

    private static bool _registered;

    public static void Register()
    {
        if (!_registered)
        {
            _registered = true;
            EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnMouseWheel));
        }
    }

    private static void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // The outermost area sees the event first and decides for all areas inside it.
        if (e.Handled || Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || SystemParameters.WheelScrollLines < 0)
        {
            return;
        }

        var sideways = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (Find(e.OriginalSource as DependencyObject, e.Delta, sideways) is { } viewer)
        {
            Scroll(viewer, e.Delta, sideways);
            e.Handled = true;
        }
    }

    private static ScrollViewer? Find(DependencyObject? element, int delta, bool sideways)
    {
        for (; element is not null; element = Parent(element))
        {
            if (element is ChartElement { UsesWheel: true })
            {
                return null;
            }

            if (element is ScrollViewer viewer && CanMove(viewer, delta, sideways))
            {
                return ScrollsByItem(viewer) ? null : viewer;
            }
        }

        return null;
    }

    private static DependencyObject? Parent(DependencyObject element) =>
        element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

    private static bool CanMove(ScrollViewer viewer, int delta, bool sideways)
    {
        var (offset, end) = sideways ? (viewer.HorizontalOffset, viewer.ScrollableWidth) : (viewer.VerticalOffset, viewer.ScrollableHeight);
        return delta > 0 ? offset > 0 : offset < end;
    }

    private static bool ScrollsByItem(ScrollViewer viewer) =>
        viewer is { CanContentScroll: true, TemplatedParent: ItemsControl list } && VirtualizingPanel.GetScrollUnit(list) == ScrollUnit.Item;

    private static void Scroll(ScrollViewer viewer, int delta, bool sideways)
    {
        var property = sideways ? HorizontalProperty : VerticalProperty;
        var offset = sideways ? viewer.HorizontalOffset : viewer.VerticalOffset;
        var end = sideways ? viewer.ScrollableWidth : viewer.ScrollableHeight;
        var running = viewer.GetValue(TargetProperty) as double?;
        var target = Math.Clamp((running ?? offset) - (delta / (double)Notch * SystemParameters.WheelScrollLines * PixelsPerLine), 0, end);

        // Touchpads send many small steps, which are smooth already.
        if (!Motion.Enabled || delta % Notch != 0)
        {
            viewer.BeginAnimation(property, null);
            viewer.ClearValue(TargetProperty);
            viewer.SetValue(property, target);
            return;
        }

        viewer.SetValue(TargetProperty, target);
        var animation = Motion.Animate(offset, target, Motion.Normal);
        animation.Completed += (_, _) =>
        {
            // A newer movement has replaced this one when the target differs.
            if (viewer.GetValue(TargetProperty) as double? == target)
            {
                viewer.ClearValue(TargetProperty);
                viewer.SetValue(property, target);
            }
        };
        viewer.BeginAnimation(property, animation);
    }

    private static DependencyProperty Offset(string name, Action<ScrollViewer, double> apply) => DependencyProperty.RegisterAttached(
        name, typeof(double), typeof(SmoothScroll), new PropertyMetadata(double.NaN, (d, e) =>
        {
            if (d is ScrollViewer viewer && e.NewValue is double value && !double.IsNaN(value))
            {
                apply(viewer, value);
            }
        }));
}
