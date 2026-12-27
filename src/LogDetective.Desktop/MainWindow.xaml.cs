using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.ViewModels;

namespace LogDetective.Desktop;

public partial class MainWindow : Window
{
    private const double MinSidePanelWidth = 180;
    private const double MaxSidePanelWidth = 520;

    private readonly MainViewModel _viewModel;
    private IInputElement? _focusBeforeQuickAccess;

    static MainWindow() => SmoothScroll.Register();

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
        {
            await _viewModel.OpenPathsAsync(paths);
        }
    }

    private void OnResizeSidePanel(object sender, DragDeltaEventArgs e) =>
        SidePanel.Width = Math.Clamp(SidePanel.Width + e.HorizontalChange, MinSidePanelWidth, MaxSidePanelWidth);

    private void OnWorkspaceMenuOpened(object sender, RoutedEventArgs e)
    {
        // The event also comes from the menus inside this one.
        if (e.OriginalSource == sender)
        {
            _viewModel.Home.RefreshCommand.Execute(null);
        }
    }

    // ---- Quick access ------------------------------------------------------------------------------------------

    private void OnQuickAccessVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            _focusBeforeQuickAccess = Keyboard.FocusedElement;
            QuickAccessText.Focus();
        }
        else
        {
            _focusBeforeQuickAccess?.Focus();
        }
    }

    private void OnQuickAccessBackgroundClick(object sender, MouseButtonEventArgs e) => _viewModel.QuickAccess.CloseCommand.Execute(null);

    private void OnQuickAccessSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0)
        {
            ((ListBox)sender).ScrollIntoView(e.AddedItems[0]);
        }
    }
}
