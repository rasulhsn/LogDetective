using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LogDetective.Desktop.ViewModels.Remote;

namespace LogDetective.Desktop.Views;

public partial class RemoteExplorerView : UserControl
{
    public RemoteExplorerView() => InitializeComponent();

    private RemoteExplorerViewModel? Explorer => (DataContext as RemoteWizardViewModel)?.Explorer;

    private void OnTreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // The tree also follows the list; only a choice of the user leads somewhere else.
        if (e.NewValue is RemoteTreeNode { Path.Length: > 0 } node && Explorer is { } explorer && node.Path != explorer.Directory)
        {
            explorer.GoCommand.Execute(node.Path);
        }
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindRow(source) is { Item: RemoteEntryRow row })
        {
            Explorer?.OpenEntryCommand.Execute(row);
        }
    }

    private void OnFilesKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                Explorer?.OpenEntryCommand.Execute(Files.SelectedItem);
                break;
            case Key.Space:
                Explorer?.ToggleChosenCommand.Execute(Files.SelectedItems);
                break;
            case Key.Back:
                Explorer?.UpCommand.Execute(null);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnPreviewChanged(object sender, TextChangedEventArgs e)
    {
        // The new text has no lines to scroll to before it was laid out.
        var box = (TextBox)sender;
        Dispatcher.BeginInvoke(Explorer?.Preview is { IsEnd: true } ? box.ScrollToEnd : box.ScrollToHome, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static DataGridRow? FindRow(DependencyObject? element)
    {
        // A click on the check box is not a double click on its row.
        while (element is not null and not DataGridRow and not CheckBox)
        {
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }

        return element as DataGridRow;
    }
}
