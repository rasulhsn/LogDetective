using System.Windows.Controls;

namespace LogDetective.Desktop.Views;

public partial class InvestigationView : UserControl
{
    public InvestigationView() => InitializeComponent();

    private void OnDiagramScrolled(object sender, ScrollChangedEventArgs e) => DiagramHeader.ScrollToHorizontalOffset(e.HorizontalOffset);
}
