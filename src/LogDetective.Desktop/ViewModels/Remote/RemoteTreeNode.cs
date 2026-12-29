using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LogDetective.Desktop.ViewModels.Remote;

/// <summary>One directory of the tree. Its subdirectories are asked for when it is opened for the first time.</summary>
public sealed partial class RemoteTreeNode : ObservableObject
{
    private readonly Action<RemoteTreeNode>? _open;

    public RemoteTreeNode(string name, string path, Action<RemoteTreeNode> open)
    {
        (Name, Path, _open) = (name, path, open);
        Children.Add(new RemoteTreeNode());
    }

    /// <summary>Stands for subdirectories that were not asked for yet, so the node can be opened.</summary>
    private RemoteTreeNode() => (Name, Path) = ("…", string.Empty);

    public string Name { get; }

    public string Path { get; }

    public ObservableCollection<RemoteTreeNode> Children { get; } = [];

    /// <summary>True once the children come from the server.</summary>
    public bool IsLoaded { get; private set; }

    [ObservableProperty] private bool isExpanded;
    [ObservableProperty] private bool isSelected;

    partial void OnIsExpandedChanged(bool value)
    {
        if (value && !IsLoaded)
        {
            _open?.Invoke(this);
        }
    }

    /// <summary>Takes over what the server listed. Nodes that are still there keep their state.</summary>
    public void SetChildren(IEnumerable<(string Name, string Path)> directories)
    {
        var known = Children.Where(c => c.Path.Length > 0).ToDictionary(c => c.Path, StringComparer.Ordinal);
        Children.Clear();
        foreach (var (name, path) in directories.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            Children.Add(known.GetValueOrDefault(path) ?? new RemoteTreeNode(name, path, _open!));
        }

        IsLoaded = true;
    }

    /// <summary>The child with this path. It is added when the directory above it cannot be listed.</summary>
    public RemoteTreeNode Child(string name, string path)
    {
        if (Children.FirstOrDefault(c => c.Path == path) is { } found)
        {
            return found;
        }

        var added = new RemoteTreeNode(name, path, _open!);
        Children.Insert(0, added);
        return added;
    }
}
