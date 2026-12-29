using System.Windows;
using LogDetective.Desktop.Views;
using Microsoft.Win32;

namespace LogDetective.Desktop.Services;

public sealed class DialogService : IDialogService
{
    private const string LogFilter =
        "Log files|*.log;*.txt;*.json;*.jsonl;*.ndjson;*.clef;*.csv;*.xml;*.gz;*.zip;*.out;*.err|All files|*.*";

    private static Window? Owner => System.Windows.Application.Current?.MainWindow;

    public IReadOnlyList<string> OpenFiles(string title)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = LogFilter, Multiselect = true, CheckFileExists = true };
        return dialog.ShowDialog(Owner) == true ? dialog.FileNames : [];
    }

    public string? OpenFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog(Owner) == true ? dialog.FolderName : null;
    }

    public string? OpenFile(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public string? SaveFile(string title, string filter, string defaultFileName)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = filter, FileName = defaultFileName, AddExtension = true };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public void ShowInfo(string title, string message) =>
        MessageBox.Show(Owner!, message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public void ShowError(string title, string message) =>
        MessageBox.Show(Owner!, message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    public bool Confirm(string title, string message) =>
        MessageBox.Show(Owner!, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public string? Prompt(string title, string label, string? initialValue = null)
    {
        var dialog = new InputDialog(title, label, initialValue) { Owner = Owner };
        return dialog.ShowDialog() == true ? dialog.Value : null;
    }

    public bool ShowPage(string title, IDialogPage page)
    {
        var window = new PageWindow(title, page) { Owner = Owner };
        window.ShowDialog();
        return window.IsCompleted;
    }
}
