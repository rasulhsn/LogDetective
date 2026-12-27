using System.Windows.Controls;
using LogDetective.Application.Ldql.Syntax;

namespace LogDetective.Desktop.Views;

public partial class QueryView : UserControl
{
    public QueryView() => InitializeComponent();

    private void OnDiagnosticSelected(object sender, SelectionChangedEventArgs e)
    {
        if (DiagnosticList.SelectedItem is LdqlDiagnostic diagnostic && Editor.IsVisible)
        {
            Editor.Select(diagnostic.Span);
        }
    }
}
