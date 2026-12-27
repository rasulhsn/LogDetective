using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LogDetective.Desktop.ViewModels;

/// <summary>Something that can be found by name and run.</summary>
public sealed record PaletteItem(string Title, string Group, string Icon, string? Shortcut, ICommand Command, object? Parameter = null)
{
    public bool Matches(IEnumerable<string> words) =>
        words.All(w => Title.Contains(w, StringComparison.OrdinalIgnoreCase) || Group.Contains(w, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Quick access (Ctrl+K): finds pages, commands and saved queries by name.</summary>
public sealed partial class CommandPaletteViewModel(Func<IEnumerable<PaletteItem>> items) : ObservableObject
{
    private IReadOnlyList<PaletteItem> _all = [];

    [ObservableProperty]
    private bool isOpen;

    [ObservableProperty]
    private string text = string.Empty;

    [ObservableProperty]
    private PaletteItem? selected;

    public ObservableCollection<PaletteItem> Results { get; } = [];

    [RelayCommand]
    private void Open()
    {
        _all = [.. items().Where(i => i.Command.CanExecute(i.Parameter))];
        Text = string.Empty;
        Filter();
        IsOpen = true;
    }

    [RelayCommand]
    private void Close() => IsOpen = false;

    [RelayCommand]
    private void Next() => Move(1);

    [RelayCommand]
    private void Previous() => Move(-1);

    [RelayCommand]
    private void Run(PaletteItem? item)
    {
        if ((item ?? Selected) is { } chosen)
        {
            IsOpen = false;
            chosen.Command.Execute(chosen.Parameter);
        }
    }

    partial void OnTextChanged(string value) => Filter();

    private void Filter()
    {
        var words = Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Results.Clear();

        // A title that starts with the text is the most likely meaning.
        foreach (var item in _all.Where(i => i.Matches(words)).OrderBy(i => words.Length > 0 && i.Title.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) ? 0 : 1))
        {
            Results.Add(item);
        }

        Selected = Results.FirstOrDefault();
    }

    private void Move(int step)
    {
        if (Results.Count > 0)
        {
            var index = Selected is null ? 0 : Results.IndexOf(Selected) + step;
            Selected = Results[(index + Results.Count) % Results.Count];
        }
    }
}
