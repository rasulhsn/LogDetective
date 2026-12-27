using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LogDetective.Desktop.Navigation;

/// <summary>An entry of the navigation.</summary>
public sealed partial class PageLink(string title, string icon, string hint, string? shortcut, Type page, ICommand open) : ObservableObject
{
    public string Title => title;

    public string Icon => icon;

    public string Hint => hint;

    public string? Shortcut => shortcut;

    public string ToolTip => shortcut is null ? $"{title}\n{hint}" : $"{title}  ({shortcut})\n{hint}";

    /// <summary>Type of the page's view model.</summary>
    public Type Page => page;

    public ICommand Open => open;

    [ObservableProperty]
    private bool isCurrent;
}

/// <summary>Pages that belong together. The first group has no title.</summary>
public sealed record PageGroup(string? Title, IReadOnlyList<PageLink> Pages);
