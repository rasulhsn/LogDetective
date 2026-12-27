using System.Windows.Input;

namespace LogDetective.Desktop.Navigation;

/// <summary>A page with one main action. F5, Esc and Ctrl+E reach it wherever the keyboard focus is.</summary>
public interface IRunnablePage
{
    ICommand RunPage { get; }

    ICommand CancelPage { get; }

    /// <summary>Null when the page has no export of its own; the shortcut then exports the records of the explorer.</summary>
    ICommand? ExportPage => null;
}
