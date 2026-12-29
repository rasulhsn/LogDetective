using System.Windows;

namespace LogDetective.Desktop.Controls;

/// <summary>
/// Tells the styles inside an element that it became narrow, so that they can use a compact form. The width counts, not the
/// window: side panels and a high scaling take space too.
/// </summary>
public static class Narrow
{
    /// <summary>Width in device-independent pixels below which <see cref="IsNarrowProperty"/> is true.</summary>
    public static readonly DependencyProperty BelowProperty = DependencyProperty.RegisterAttached("Below", typeof(double), typeof(Narrow), new PropertyMetadata(0.0, OnBelowChanged));

    public static readonly DependencyProperty IsNarrowProperty = DependencyProperty.RegisterAttached("IsNarrow", typeof(bool), typeof(Narrow), new PropertyMetadata(false));

    public static double GetBelow(DependencyObject element) => (double)element.GetValue(BelowProperty);

    public static void SetBelow(DependencyObject element, double value) => element.SetValue(BelowProperty, value);

    public static bool GetIsNarrow(DependencyObject element) => (bool)element.GetValue(IsNarrowProperty);

    public static void SetIsNarrow(DependencyObject element, bool value) => element.SetValue(IsNarrowProperty, value);

    private static void OnBelowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement element)
        {
            element.SizeChanged -= OnSizeChanged;
            element.SizeChanged += OnSizeChanged;
        }
    }

    private static void OnSizeChanged(object sender, SizeChangedEventArgs e) => SetIsNarrow((FrameworkElement)sender, e.NewSize.Width < GetBelow((FrameworkElement)sender));
}
