using System.Windows;
using System.Windows.Controls;

namespace LogDetective.Desktop.Views;

public partial class TimelinePanel : UserControl
{
    public static readonly DependencyProperty CursorTimeProperty = DependencyProperty.Register(nameof(CursorTime), typeof(DateTimeOffset?), typeof(TimelinePanel));

    public TimelinePanel() => InitializeComponent();

    /// <summary>Position of the replay, or null.</summary>
    public DateTimeOffset? CursorTime
    {
        get => (DateTimeOffset?)GetValue(CursorTimeProperty);
        set => SetValue(CursorTimeProperty, value);
    }
}
