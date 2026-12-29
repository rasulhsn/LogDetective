namespace LogDetective.Desktop.Services;

/// <summary>UI dialogs behind an interface so view models stay free of WPF window code.</summary>
public interface IDialogService
{
    IReadOnlyList<string> OpenFiles(string title);

    string? OpenFolder(string title);

    string? OpenFile(string title, string filter);

    string? SaveFile(string title, string filter, string defaultFileName);

    void ShowInfo(string title, string message);

    void ShowError(string title, string message);

    bool Confirm(string title, string message);

    string? Prompt(string title, string label, string? initialValue = null);

    /// <summary>Shows a page in a window and waits until it is closed. True when the user completed it.</summary>
    bool ShowPage(string title, IDialogPage page);
}
