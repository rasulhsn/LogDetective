namespace LogDetective.Desktop.Services;

/// <summary>A view model that is shown in a window of its own. The view comes from the data template of its type.</summary>
public interface IDialogPage
{
    /// <summary>Closes the window. True when the user finished, false when the work was given up.</summary>
    event Action<bool>? CloseRequested;

    /// <summary>Called when the user closes the window or presses Escape.</summary>
    void Cancel();
}
