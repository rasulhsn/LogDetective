using System.Windows;
using System.Windows.Threading;

namespace LogDetective.Desktop.Services;

public static class UiDispatcher
{
    /// <summary>How long a stream of results may work before it lets the window handle input and draw.</summary>
    public static readonly TimeSpan Slice = TimeSpan.FromMilliseconds(15);

    /// <summary>
    /// Yields to the dispatcher below input and render priority, so a stream of result batches never starves
    /// rendering or user input (NFR-002).
    /// </summary>
    public static async Task YieldAsync()
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && dispatcher.CheckAccess())
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
    }

    public static void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Clipboard is busy (another process holds it); ignoring is the standard behaviour.
        }
    }
}
