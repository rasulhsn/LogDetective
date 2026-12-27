using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LogDetective.Desktop.ViewModels.Builder;

/// <summary>
/// Part of an editable tree. A change anywhere below reaches the root as one event, and an item of a list can move or
/// remove itself, so its view needs no knowledge of what contains it.
/// </summary>
public abstract partial class EditNode : ObservableObject
{
    private IEditList? _list;

    public event EventHandler? Changed;

    /// <summary>Why this part cannot be used yet.</summary>
    [ObservableProperty]
    private string? error;

    public bool IsListItem => _list is not null;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (IsEdit(e.PropertyName))
        {
            RaiseChanged();
        }
    }

    /// <summary>False for properties that only describe the state of the editor.</summary>
    protected virtual bool IsEdit(string? propertyName) => propertyName is not (nameof(Error) or nameof(IsListItem));

    internal void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    internal void Attach(IEditList? list)
    {
        _list = list;
        OnPropertyChanged(nameof(IsListItem));
    }

    /// <summary>Forwards changes of a fixed child.</summary>
    protected T Own<T>(T child) where T : EditNode
    {
        child.Changed += (_, _) => RaiseChanged();
        return child;
    }

    [RelayCommand] private void Delete() => _list?.Delete(this);

    [RelayCommand] private void MoveEarlier() => _list?.MoveBy(this, -1);

    [RelayCommand] private void MoveLater() => _list?.MoveBy(this, 1);
}

internal interface IEditList
{
    void Delete(EditNode item);

    void MoveBy(EditNode item, int offset);
}

/// <summary>Children of an <see cref="EditNode"/>. Removed children are detached.</summary>
public sealed class EditList<T>(EditNode owner) : ObservableCollection<T>, IEditList where T : EditNode
{
    public void Reset(IEnumerable<T> items)
    {
        Clear();
        foreach (var item in items)
        {
            Add(item);
        }
    }

    void IEditList.Delete(EditNode item) => Remove((T)item);

    void IEditList.MoveBy(EditNode item, int offset)
    {
        var from = IndexOf((T)item);
        if (from >= 0 && from + offset >= 0 && from + offset < Count)
        {
            Move(from, from + offset);
        }
    }

    protected override void InsertItem(int index, T item)
    {
        base.InsertItem(index, item);
        item.Attach(this);
        item.Changed += OnChildChanged;
        owner.RaiseChanged();
    }

    protected override void RemoveItem(int index)
    {
        Detach(this[index]);
        base.RemoveItem(index);
        owner.RaiseChanged();
    }

    protected override void MoveItem(int oldIndex, int newIndex)
    {
        base.MoveItem(oldIndex, newIndex);
        owner.RaiseChanged();
    }

    protected override void ClearItems()
    {
        foreach (var item in this)
        {
            Detach(item);
        }

        base.ClearItems();
        owner.RaiseChanged();
    }

    private void Detach(T item)
    {
        item.Changed -= OnChildChanged;
        item.Attach(null);
    }

    private void OnChildChanged(object? sender, EventArgs e) => owner.RaiseChanged();
}
