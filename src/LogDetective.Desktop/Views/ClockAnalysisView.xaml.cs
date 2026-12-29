using System.Windows.Controls;
using System.Windows.Input;
using LogDetective.Desktop.ViewModels.Investigation;

namespace LogDetective.Desktop.Views;

public partial class ClockAnalysisView : UserControl
{
    public ClockAnalysisView() => InitializeComponent();

    private void OnFindingDoubleClick(object sender, MouseButtonEventArgs e) => (DataContext as ClockAnalysisViewModel)?.OpenEvidenceCommand.Execute(null);
}
