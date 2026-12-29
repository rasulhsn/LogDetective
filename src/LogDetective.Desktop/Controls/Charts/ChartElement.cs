using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using LogDetective.Application.Visualization;

namespace LogDetective.Desktop.Controls.Charts;

/// <summary>
/// Base of the drawn views. Brushes come from the theme and repaint the view when the theme changes. The views only draw
/// and report clicks; what they show is computed by the application layer.
/// </summary>
public abstract class ChartElement : FrameworkElement
{
    protected const int SeriesCount = 7;

    public static readonly DependencyProperty ForegroundProperty = Brush(nameof(Foreground));
    public static readonly DependencyProperty MutedProperty = Brush(nameof(Muted));
    public static readonly DependencyProperty LineProperty = Brush(nameof(Line));
    public static readonly DependencyProperty SurfaceProperty = Brush(nameof(Surface));
    public static readonly DependencyProperty AccentProperty = Brush(nameof(Accent));
    public static readonly DependencyProperty HoverProperty = Brush(nameof(Hover));
    public static readonly DependencyProperty SelectionProperty = Brush(nameof(Selection));
    public static readonly DependencyProperty ErrorProperty = Brush(nameof(Error));
    public static readonly DependencyProperty WarningProperty = Brush(nameof(Warning));
    public static readonly DependencyProperty SuccessProperty = Brush(nameof(Success));
    private static readonly DependencyProperty[] SeriesProperties = Enumerable.Range(1, SeriesCount).Select(i => Brush("Series" + i)).ToArray();

    private static readonly Typeface Regular = new("Segoe UI");
    private static readonly Typeface SemiBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    protected ChartElement()
    {
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        SetResourceReference(ForegroundProperty, "ForegroundBrush");
        SetResourceReference(MutedProperty, "MutedForegroundBrush");
        SetResourceReference(LineProperty, "BorderBrush");
        SetResourceReference(SurfaceProperty, "PanelBackgroundBrush");
        SetResourceReference(AccentProperty, "AccentBrush");
        SetResourceReference(HoverProperty, "HoverBrush");
        SetResourceReference(SelectionProperty, "SelectionBrush");
        SetResourceReference(ErrorProperty, "SeverityErrorBrush");
        SetResourceReference(WarningProperty, "SeverityWarningBrush");
        SetResourceReference(SuccessProperty, "SuccessBrush");
        for (var i = 0; i < SeriesCount; i++)
        {
            SetResourceReference(SeriesProperties[i], $"Series{i + 1}Brush");
        }
    }

    public Brush Foreground => (Brush)GetValue(ForegroundProperty);
    public Brush Muted => (Brush)GetValue(MutedProperty);
    public Brush Line => (Brush)GetValue(LineProperty);
    public Brush Surface => (Brush)GetValue(SurfaceProperty);
    public Brush Accent => (Brush)GetValue(AccentProperty);
    public Brush Hover => (Brush)GetValue(HoverProperty);
    public Brush Selection => (Brush)GetValue(SelectionProperty);
    public Brush Error => (Brush)GetValue(ErrorProperty);
    public Brush Warning => (Brush)GetValue(WarningProperty);
    public Brush Success => (Brush)GetValue(SuccessProperty);

    /// <summary>Colour of a series by its fixed number. Series after the last colour share the neutral one.</summary>
    protected Brush Series(int index) => index is >= 0 and < SeriesCount ? (Brush)GetValue(SeriesProperties[index]) : Muted;

    protected static Pen Pen(Brush brush, double thickness = 1, bool dashed = false)
    {
        var pen = new Pen(brush, thickness) { DashStyle = dashed ? new DashStyle([4, 3], 0) : DashStyles.Solid };
        pen.Freeze();
        return pen;
    }

    /// <summary>The view zooms with the mouse wheel, so a surrounding panel must not scroll.</summary>
    internal virtual bool UsesWheel => false;

    /// <summary>The same hue at a lower strength.</summary>
    protected static Brush Fade(Brush brush, double opacity)
    {
        var faded = brush.Clone();
        faded.Opacity = opacity;
        faded.Freeze();
        return faded;
    }

    protected FormattedText Text(string text, double size, Brush brush, bool bold = false, double maxWidth = 0)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold ? SemiBold : Regular, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
        };
        if (maxWidth > 0)
        {
            formatted.MaxTextWidth = maxWidth;
        }

        return formatted;
    }

    /// <summary>Fills the area so that the mouse is noticed everywhere.</summary>
    protected void DrawSurface(DrawingContext context) => context.DrawRectangle(Surface, null, new Rect(RenderSize));

    /// <summary>Two-way property that repaints the view.</summary>
    protected static DependencyProperty Register<TOwner, T>(string name, T defaultValue, FrameworkPropertyMetadataOptions options = FrameworkPropertyMetadataOptions.AffectsRender, PropertyChangedCallback? changed = null) =>
        DependencyProperty.Register(name, typeof(T), typeof(TOwner), new FrameworkPropertyMetadata(defaultValue, options, changed));

    /// <summary>Makes the name of the view, which describes its content, known to screen readers.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ChartElement owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => Owner.GetType().Name;

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

        protected override bool IsControlElementCore() => true;
    }

    protected static Point ToPoint(ProjectedPoint p) => new(p.X, p.Y);

    private static DependencyProperty Brush(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(ChartElement), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
}
