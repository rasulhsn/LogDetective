using System.Windows;

namespace LogDetective.Desktop.Views;

public partial class InputDialog : Window
{
    public InputDialog(string title, string label, string? initialValue)
    {
        InitializeComponent();
        Title = title;
        LabelText.Text = label;
        ValueBox.Text = initialValue ?? string.Empty;
        Loaded += (_, _) =>
        {
            ValueBox.Focus();
            ValueBox.SelectAll();
        };
    }

    public string Value => ValueBox.Text.Trim();

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (Value.Length == 0)
        {
            ValueBox.Focus();
            return;
        }

        DialogResult = true;
    }
}
