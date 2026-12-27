using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace LogDetective.Desktop.Controls;

/// <summary>
/// Short transitions of the user interface. They follow the Windows setting "Animation effects": when it is off, every
/// change is immediate.
/// </summary>
public static class Motion
{
    private const double RevealDistance = 10;

    private static readonly IEasingFunction EaseOut = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });

    public static readonly DependencyProperty RevealWhenShownProperty = DependencyProperty.RegisterAttached(
        "RevealWhenShown", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnRevealWhenShownChanged));

    public static bool Enabled { get; set; } = SystemParameters.ClientAreaAnimation;

    /// <summary>Hover, focus and selection.</summary>
    public static Duration Fast => Of(120);

    /// <summary>Panels that open and close.</summary>
    public static Duration Normal => Of(200);

    public static IEasingFunction Ease => EaseOut;

    public static bool GetRevealWhenShown(DependencyObject element) => (bool)element.GetValue(RevealWhenShownProperty);

    public static void SetRevealWhenShown(DependencyObject element, bool value) => element.SetValue(RevealWhenShownProperty, value);

    /// <summary>Fades an element in while it moves up a little. Does nothing when animations are off.</summary>
    public static void Reveal(UIElement element)
    {
        if (!Enabled)
        {
            return;
        }

        // The animation starts after the first layout; otherwise a page that takes a moment to build would skip it.
        element.Opacity = 0;
        element.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            element.Opacity = 1;
            element.BeginAnimation(UIElement.OpacityProperty, Animate(0, 1, Of(150)));
            var position = new TranslateTransform();
            element.RenderTransform = position;
            position.BeginAnimation(TranslateTransform.YProperty, Animate(RevealDistance, 0, Of(220)));
        });
    }

    /// <summary>An animation that hands the property back when it ends.</summary>
    internal static DoubleAnimation Animate(double from, double to, Duration duration) =>
        new(from, to, duration, FillBehavior.Stop) { EasingFunction = EaseOut };

    private static Duration Of(int milliseconds) => new(TimeSpan.FromMilliseconds(Enabled ? milliseconds : 0));

    private static T Freeze<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }

    private static void OnRevealWhenShownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.IsVisibleChanged -= OnIsVisibleChanged;
        if (e.NewValue is true)
        {
            element.IsVisibleChanged += OnIsVisibleChanged;
        }
    }

    private static void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Reveal((UIElement)sender);
        }
    }
}

/// <summary>Shows content with a transition each time it changes, for example the selected tab.</summary>
public sealed class RevealPresenter : ContentPresenter
{
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ContentProperty && e.NewValue is not null && IsLoaded)
        {
            Motion.Reveal(this);
        }
    }
}
