using System.Windows;
using System.Windows.Controls;
using LogDetective.Desktop.ViewModels;

namespace LogDetective.Desktop.Views;

public partial class SequenceMatchPanel : UserControl
{
    public static readonly DependencyProperty SelectedStepProperty = DependencyProperty.Register(
        nameof(SelectedStep), typeof(SequenceStepRow), typeof(SequenceMatchPanel), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public SequenceMatchPanel() => InitializeComponent();

    public SequenceStepRow? SelectedStep
    {
        get => (SequenceStepRow?)GetValue(SelectedStepProperty);
        set => SetValue(SelectedStepProperty, value);
    }
}
