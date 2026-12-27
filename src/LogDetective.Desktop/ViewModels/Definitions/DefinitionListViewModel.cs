using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Definitions;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Desktop.ViewModels.Definitions;

/// <summary>
/// A list of definitions with its editor: create, copy, save, delete, import and export. Everything specific to one kind
/// of definition is in the derived class.
/// </summary>
public abstract partial class DefinitionListViewModel : ObservableObject
{
    public abstract string Title { get; }

    public abstract string Help { get; }

    public ObservableCollection<DefinitionItem> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DuplicateCommand), nameof(DeleteCommand), nameof(RevertCommand))]
    private DefinitionItem? selected;

    public bool HasSelection => Selected is not null;

    [ObservableProperty] private string? status;
    [ObservableProperty] private StatusKind statusKind;

    /// <summary>Extra settings that belong to the whole list, or null.</summary>
    public virtual object? Settings => null;

    [RelayCommand] private void New() => AddNew();

    [RelayCommand(CanExecute = nameof(HasSelection))] private void Duplicate() => DuplicateSelected();

    [RelayCommand(CanExecute = nameof(HasSelection))] private Task SaveAsync() => SaveSelectedAsync();

    [RelayCommand(CanExecute = nameof(HasSelection))] private Task DeleteAsync() => DeleteSelectedAsync();

    [RelayCommand(CanExecute = nameof(HasSelection))] private void Revert() => RevertSelected();

    [RelayCommand] private Task ImportAsync() => ImportFileAsync();

    [RelayCommand] private Task ExportAsync() => ExportFileAsync();

    protected abstract void AddNew();

    protected abstract void DuplicateSelected();

    protected abstract Task SaveSelectedAsync();

    protected abstract Task DeleteSelectedAsync();

    protected abstract void RevertSelected();

    protected abstract Task ImportFileAsync();

    protected abstract Task ExportFileAsync();

    protected void Report(string message, StatusKind kind)
    {
        Status = message;
        StatusKind = kind;
    }
}

public abstract class DefinitionListViewModel<T, TItem> : DefinitionListViewModel
    where T : class
    where TItem : DefinitionItem<T>
{
    private readonly WorkspaceSession _session;
    private readonly IDialogService _dialogs;

    protected DefinitionListViewModel(WorkspaceSession session, IDialogService dialogs)
    {
        _session = session;
        _dialogs = dialogs;
        session.WorkspaceSwitched += (_, _) => Load();
    }

    protected WorkspaceSession Session => _session;

    protected IDialogService Dialogs => _dialogs;

    /// <summary>Name of the kind in exported files.</summary>
    protected abstract string Kind { get; }

    protected abstract IReadOnlyList<T> Read(Workspace workspace);

    protected abstract Workspace Write(Workspace workspace, IReadOnlyList<T> items);

    protected abstract string IdOf(T item);

    protected abstract T CreateNew(string id);

    protected abstract T Copy(T item, string id, string? name = null);

    protected abstract TItem Edit(T item);

    protected abstract IReadOnlyList<string> Validate(T item);

    /// <summary>Last chance to change a definition before it replaces the stored one, for example to add a version.</summary>
    protected virtual T Prepare(T item, T? stored) => item;

    protected virtual void OnSaved(TItem item, T stored)
    {
    }

    public void Load()
    {
        Items.Clear();
        foreach (var item in Read(_session.Workspace))
        {
            Items.Add(Track(Edit(item), isModified: false));
        }

        Selected = Items.FirstOrDefault();
        Status = null;
    }

    public void EnsureLoaded()
    {
        if (Items.Count == 0 && _session.Current is not null)
        {
            Load();
        }
    }

    /// <summary>Adds an unsaved definition and selects it.</summary>
    public TItem Add(T definition)
    {
        var item = Track(Edit(definition), isModified: true);
        Items.Add(item);
        Selected = item;
        return item;
    }

    protected override void AddNew() => Add(CreateNew(NewId()));

    protected override void DuplicateSelected()
    {
        var source = (TItem)Selected!;
        try
        {
            Add(Copy(source.ToDefinition(), NewId(), source.Name + " (copy)"));
        }
        catch (FormatException ex)
        {
            Report(ex.Message, StatusKind.Error);
        }
    }

    protected override async Task SaveSelectedAsync()
    {
        var item = (TItem)Selected!;
        T definition;
        try
        {
            definition = item.ToDefinition();
        }
        catch (FormatException ex)
        {
            item.Problems = [ex.Message];
            Report("Not saved. Correct the problems first.", StatusKind.Error);
            return;
        }

        item.Problems = Validate(definition);
        if (item.Problems.Count > 0)
        {
            Report("Not saved. Correct the problems first.", StatusKind.Error);
            return;
        }

        var stored = Read(_session.Workspace).ToList();
        var index = stored.FindIndex(d => IdOf(d) == item.Id);
        definition = Prepare(definition, index < 0 ? null : stored[index]);
        if (index < 0)
        {
            stored.Add(definition);
        }
        else
        {
            stored[index] = definition;
        }

        await _session.UpdateAsync(w => Write(w, stored));
        item.IsModified = false;
        OnSaved(item, definition);
        Report($"'{item.Name}' was saved.", StatusKind.Success);
    }

    protected override async Task DeleteSelectedAsync()
    {
        var item = Selected!;
        if (!_dialogs.Confirm($"Delete {Title.ToLowerInvariant()}", $"Delete '{item.Name}'?"))
        {
            return;
        }

        if (Read(_session.Workspace).Any(d => IdOf(d) == item.Id))
        {
            await _session.UpdateAsync(w => Write(w, Read(w).Where(d => IdOf(d) != item.Id).ToList()));
        }

        var index = Items.IndexOf(item);
        Items.Remove(item);
        Selected = Items.Count == 0 ? null : Items[Math.Min(index, Items.Count - 1)];
        Report($"'{item.Name}' was deleted.", StatusKind.Neutral);
    }

    protected override void RevertSelected()
    {
        var index = Items.IndexOf(Selected!);
        if (Read(_session.Workspace).FirstOrDefault(d => IdOf(d) == Selected!.Id) is not { } stored)
        {
            Items.RemoveAt(index);
            Selected = Items.FirstOrDefault();
            return;
        }

        Items[index] = Track(Edit(stored), isModified: false);
        Selected = Items[index];
        Report("Changes were discarded.", StatusKind.Neutral);
    }

    protected override async Task ImportFileAsync()
    {
        if (_dialogs.OpenFile($"Import {Title.ToLowerInvariant()}", "Log Detective definitions (*.json)|*.json|All files|*.*") is not { } path)
        {
            return;
        }

        try
        {
            if (new FileInfo(path).Length > DefinitionFile.MaxBytes)
            {
                throw new InvalidDataException("The file is too large to be a definition file.");
            }

            var stored = Read(_session.Workspace).ToList();
            var added = new List<T>();
            var rejected = new List<string>();
            foreach (var item in DefinitionFile.Read<T>(Kind, await File.ReadAllTextAsync(path)))
            {
                // An imported definition never replaces one that exists.
                var definition = stored.Concat(added).Any(d => IdOf(d) == IdOf(item)) ? Copy(item, NewId()) : item;
                if (Validate(definition) is { Count: > 0 } problems)
                {
                    rejected.Add(problems[0]);
                }
                else
                {
                    added.Add(definition);
                }
            }

            if (added.Count > 0)
            {
                await _session.UpdateAsync(w => Write(w, [.. stored, .. added]));
                foreach (var definition in added)
                {
                    Items.Add(Track(Edit(definition), isModified: false));
                }

                Selected = Items[^1];
            }

            Report($"{added.Count} imported." + (rejected.Count == 0 ? string.Empty : $" {rejected.Count} rejected: {string.Join(" ", rejected.Distinct().Take(3))}"),
                rejected.Count == 0 ? StatusKind.Success : StatusKind.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _dialogs.ShowError("Import", ex.Message);
        }
    }

    protected override async Task ExportFileAsync()
    {
        var stored = Read(_session.Workspace);
        if (stored.Count == 0)
        {
            Report("There is nothing saved to export.", StatusKind.Warning);
            return;
        }

        if (_dialogs.SaveFile($"Export {Title.ToLowerInvariant()}", "Log Detective definitions (*.json)|*.json", $"{Kind}.json") is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, DefinitionFile.Write(Kind, stored));
            Report($"{stored.Count} exported.", StatusKind.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError("Export", ex.Message);
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    private TItem Track(TItem item, bool isModified)
    {
        item.IsModified = isModified;
        item.Changed += (_, _) =>
        {
            item.IsModified = true;
            item.Problems = [];
        };
        return item;
    }
}
