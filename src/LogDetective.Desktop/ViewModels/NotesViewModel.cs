using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Desktop.ViewModels;

/// <summary>Free-text investigation notes stored with the workspace (section 9, "investigation notes").</summary>
public sealed partial class NotesViewModel(WorkspaceSession session, IDialogService dialogs, TimeProvider time) : ObservableObject
{
    public WorkspaceSession Session => session;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(EditorTitle))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    private InvestigationNote? selectedNote;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string editorText = string.Empty;

    [ObservableProperty]
    private string? status;

    public bool HasSelection => SelectedNote is not null;

    public string EditorTitle => SelectedNote is null ? "New note" : "Edit note";

    partial void OnSelectedNoteChanged(InvestigationNote? value)
    {
        EditorText = value?.Text ?? string.Empty;
        Status = null;
    }

    [RelayCommand]
    private void New()
    {
        SelectedNote = null;
        EditorText = string.Empty;
    }

    private bool CanSave() => !string.IsNullOrWhiteSpace(EditorText);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (session.Current is null)
        {
            return;
        }

        var now = time.GetUtcNow();
        var note = SelectedNote is { } existing
            ? existing with { Text = EditorText.Trim(), UpdatedAt = now }
            : new InvestigationNote { Id = Guid.NewGuid().ToString("N"), Text = EditorText.Trim(), CreatedAt = now, UpdatedAt = now };

        await session.SaveNoteAsync(note);
        SelectedNote = session.Notes.FirstOrDefault(n => n.Id == note.Id);
        Status = $"Saved {now.ToLocalTime():HH:mm:ss}. Notes are stored with the workspace and included in its export.";
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task DeleteAsync()
    {
        if (SelectedNote is not { } note || !dialogs.Confirm("Delete note", "Delete this note?"))
        {
            return;
        }

        await session.RemoveNoteAsync(note);
        SelectedNote = null;
    }

    [RelayCommand]
    private void InsertTimestamp() =>
        EditorText = (EditorText.Length == 0 || EditorText.EndsWith('\n') ? EditorText : EditorText + Environment.NewLine) +
                     $"[{time.GetLocalNow():yyyy-MM-dd HH:mm}] ";
}
