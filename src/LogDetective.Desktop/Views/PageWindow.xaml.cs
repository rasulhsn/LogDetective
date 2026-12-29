using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using LogDetective.Desktop.Services;

namespace LogDetective.Desktop.Views;

/// <summary>A resizable window around the view of an <see cref="IDialogPage"/>.</summary>
public partial class PageWindow : Window
{
    private readonly IDialogPage _page;
    private bool _finished;

    public PageWindow(string title, IDialogPage page)
    {
        InitializeComponent();
        _page = page;
        Title = title;
        DataContext = page;
        page.CloseRequested += Finish;
        Closed += (_, _) => page.CloseRequested -= Finish;
    }

    /// <summary>True when the page was completed.</summary>
    public bool IsCompleted { get; private set; }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e is { Key: Key.Escape, Handled: false })
        {
            Close();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_finished)
        {
            _finished = true;
            _page.Cancel();
        }
    }

    private void Finish(bool completed)
    {
        if (_finished)
        {
            return;
        }

        (_finished, IsCompleted) = (true, completed);
        Close();
    }
}
