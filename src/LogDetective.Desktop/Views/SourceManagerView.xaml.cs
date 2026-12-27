using System.Windows;
using System.Windows.Controls;
using LogDetective.Desktop.ViewModels;

namespace LogDetective.Desktop.Views;

public partial class SourceManagerView : UserControl
{
    public SourceManagerView()
    {
        InitializeComponent();
    }

    private void OnCloseOptions(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SettingFieldViewModel field })
        {
            field.IsDropDownOpen = false;
        }
    }
}
