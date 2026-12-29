using System.Windows;
using System.Windows.Media;
using LogDetective.Desktop.ViewModels;

namespace LogDetective.Desktop.Controls.Charts;

/// <summary>A state as a small symbol. Each state has its own shape, so colour is never the only difference.</summary>
public sealed class KindIcon : ChartElement
{
    public static readonly DependencyProperty KindProperty = Register<KindIcon, StatusKind>(nameof(Kind), StatusKind.Neutral);

    public KindIcon()
    {
        (Width, Height) = (14, 14);
        Focusable = false;
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public StatusKind Kind { get => (StatusKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    protected override void OnRender(DrawingContext context) =>
        StateMark.Draw(context, new Point(7, 7), Kind, Kind switch { StatusKind.Error => Error, StatusKind.Warning => Warning, StatusKind.Success => Success, _ => Muted }, Surface);
}
