using System.Windows;
using System.Windows.Controls;

namespace LogDetective.Desktop.Views;

public partial class WaterfallPanel : UserControl
{
    public static readonly DependencyProperty CursorTimeProperty = DependencyProperty.Register(nameof(CursorTime), typeof(DateTimeOffset?), typeof(WaterfallPanel));

    public WaterfallPanel() => InitializeComponent();

    /// <summary>Position of the replay, or null.</summary>
    public DateTimeOffset? CursorTime
    {
        get => (DateTimeOffset?)GetValue(CursorTimeProperty);
        set => SetValue(CursorTimeProperty, value);
    }
}
