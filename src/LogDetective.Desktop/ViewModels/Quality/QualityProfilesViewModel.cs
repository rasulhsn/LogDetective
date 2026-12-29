using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Quality;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Desktop.ViewModels.Quality;

public sealed record ProfileRow(QualityProfile Profile, bool IsInUse)
{
    public string Name => Profile.Name;

    public string Remark => (QualityProfiles.IsBuiltIn(Profile.Id) ? "built in" : "own") + (IsInUse ? ", in use" : string.Empty);
}

/// <summary>Profiles of the workspace: choose, copy, change, exchange.</summary>
public sealed partial class QualityProfilesViewModel : QualitySectionViewModel
{
    private const string FileFilter = "Quality profiles (*.json)|*.json|All files|*.*";

    private readonly LogQualityAnalyzer _analyzer;
    private readonly QualityProfileValidator _validator;
    private readonly WorkspaceSession _session;
    private readonly IDialogService _dialogs;
    private bool _isLoading;

    public QualityProfilesViewModel(QualityStore store, LogQualityAnalyzer analyzer, QualityProfileValidator validator, WorkspaceSession session, IDialogService dialogs) : base(store)
    {
        _analyzer = analyzer;
        _validator = validator;
        _session = session;
        _dialogs = dialogs;
        session.PropertyChanged += (_, e) =>
        {
            // Other changes of the workspace, such as prices, must not disturb the editor.
            if (e.PropertyName == nameof(WorkspaceSession.Current) && _shown is { } shown && (Settings.Profiles != shown.Profiles || Settings.SelectedProfile != shown.SelectedProfile))
            {
                Load(Selected?.Profile.Id);
            }
        };
        session.WorkspaceSwitched += (_, _) =>
        {
            _editors.Clear();
            Load(null);
        };
        Load(null);
    }

    public override QualitySection Section => QualitySection.Profiles;

    public override string Title => "Profiles & Settings";

    public override string Icon => Icons.Settings;

    public override string Hint => "Rules, weights, limits and expected fields";

    public override bool NeedsResult => false;

    private QualitySettings Settings => _session.Current?.Quality ?? new QualitySettings();

    private QualitySettings? _shown;

    /// <summary>Unsaved changes stay when the user looks at another profile.</summary>
    private readonly Dictionary<QualityProfile, ProfileEditorViewModel> _editors = new(ReferenceEqualityComparer.Instance);

    [ObservableProperty] private IReadOnlyList<ProfileRow> profiles = [];
    [ObservableProperty] private ProfileRow? selected;
    [ObservableProperty] private ProfileEditorViewModel? editor;
    [ObservableProperty] private IReadOnlyList<string> problems = [];
    [ObservableProperty] private string? message;
    [ObservableProperty] private int tab;

    public IReadOnlyList<int> EvidenceLimits { get; } = [10, 30, 60, 120, 300];

    /// <summary>Masked examples that the next analysis keeps for each finding.</summary>
    public int EvidenceLimit
    {
        get => EvidenceLimits.MinBy(l => Math.Abs(l - Settings.EvidenceLimit));
        set
        {
            if (value != Settings.EvidenceLimit)
            {
                _ = ChangeAsync(q => q with { EvidenceLimit = value });
            }
        }
    }

    protected override void Show(QualityAnalysis analysis)
    {
        // The profiles do not depend on a result.
    }

    protected override void Open(object target)
    {
        if (target is string ruleId)
        {
            Selected = Profiles.FirstOrDefault(p => p.IsInUse);
            Tab = 1;
            Editor?.ShowRule(ruleId);
        }
    }

    private void Load(string? id)
    {
        _isLoading = true;
        _shown = Settings;
        var used = QualityProfiles.Selected(_shown).Id;
        Profiles = QualityProfiles.All(_shown).Select(p => new ProfileRow(p, p.Id == used)).ToList();
        _isLoading = false;
        foreach (var gone in _editors.Keys.Where(k => !Profiles.Any(p => ReferenceEquals(p.Profile, k))).ToList())
        {
            _editors.Remove(gone);
        }

        Selected = Profiles.FirstOrDefault(p => p.Profile.Id == id) ?? Profiles.First(p => p.IsInUse);
        Edit(Selected);
        OnPropertyChanged(nameof(EvidenceLimit));
    }

    partial void OnSelectedChanging(ProfileRow? oldValue, ProfileRow? newValue) => Problems = [];

    partial void OnSelectedChanged(ProfileRow? value)
    {
        if (!_isLoading)
        {
            Edit(value);
        }
    }

    private void Edit(ProfileRow? row)
    {
        if (row is null)
        {
            Editor = null;
            return;
        }

        if (!_editors.TryGetValue(row.Profile, out var editor))
        {
            _editors[row.Profile] = editor = new ProfileEditorViewModel(row.Profile, _analyzer.Rules);
        }

        Editor = editor;
    }

    private Task ChangeAsync(Func<QualitySettings, QualitySettings> change) => _session.UpdateAsync(w => w with { Quality = change(w.Quality) });

    [RelayCommand]
    private async Task UseAsync()
    {
        if (Selected is { } row)
        {
            await ChangeAsync(q => q with { SelectedProfile = row.Profile.Id });
            Message = $"{row.Name} is used for the next analysis.";
        }
    }

    [RelayCommand]
    private async Task CopyAsync()
    {
        if (Selected is { } row)
        {
            var copy = QualityProfiles.Clone(row.Profile, QualityProfileValidator.UniqueName(row.Name + " copy", Names()));
            await AddAsync([copy], $"Created {copy.Name}. Change it, save it and use it.");
        }
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (_dialogs.Prompt("New profile", "Name:", "My profile") is { } name && !string.IsNullOrWhiteSpace(name))
        {
            await AddAsync([QualityProfiles.Clone(QualityProfiles.General, QualityProfileValidator.UniqueName(name.Trim(), Names()))], "Created with the settings of General Purpose.");
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Editor is not { IsEditable: true } editor)
        {
            return;
        }

        Message = null;
        QualityProfile profile;
        try
        {
            profile = editor.ToProfile();
        }
        catch (FormatException ex)
        {
            Problems = [ex.Message];
            return;
        }

        var found = _validator.Validate(profile);
        if (Profiles.Any(p => p.Profile.Id != profile.Id && p.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase)))
        {
            found = [new ProfileProblem(true, "Name", "Another profile has this name."), .. found];
        }

        if (found.Any(p => p.IsError))
        {
            Problems = found.Where(p => p.IsError).Select(p => p.ToString()).ToList();
            Message = "Not saved.";
            return;
        }

        await ChangeAsync(q => q with { Profiles = q.Profiles.Select(p => p.Id == profile.Id ? profile : p).ToList() });
        Problems = found.Select(p => p.ToString()).ToList();
        Message = "Saved.";
    }

    [RelayCommand]
    private void Discard()
    {
        if (Selected is { } row)
        {
            _editors.Remove(row.Profile);
            Edit(row);
            Problems = [];
            Message = "The changes were discarded.";
        }
    }

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (Selected is { } row && !QualityProfiles.IsBuiltIn(row.Profile.Id) &&
            _dialogs.Confirm("Restore defaults", $"Give '{row.Name}' the settings that it was created with? Your changes to it are lost."))
        {
            var restored = QualityProfiles.Restore(row.Profile);
            await ChangeAsync(q => q with { Profiles = q.Profiles.Select(p => p.Id == restored.Id ? restored : p).ToList() });
            Message = "The defaults are back.";
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (Selected is { } row && !QualityProfiles.IsBuiltIn(row.Profile.Id) && _dialogs.Confirm("Delete profile", $"Delete the profile '{row.Name}'? Saved results keep their numbers."))
        {
            // Without its profile the workspace falls back to the general one.
            await ChangeAsync(q => q with { Profiles = q.Profiles.Where(p => p.Id != row.Profile.Id).ToList(), SelectedProfile = q.SelectedProfile == row.Profile.Id ? QualityProfiles.General.Id : q.SelectedProfile });
            Message = $"{row.Name} was deleted.";
        }
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (Selected is not { } row || _dialogs.SaveFile("Export profile", FileFilter, $"{string.Join("_", row.Name.Split(Path.GetInvalidFileNameChars()))}.quality.json") is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, QualityProfileValidator.Export([row.Profile]));
            Message = $"Exported to {path}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problems = [ex.Message];
        }
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (_dialogs.OpenFile("Import profiles", FileFilter) is not { } path)
        {
            return;
        }

        try
        {
            var import = _validator.Import(await File.ReadAllTextAsync(path), Names());
            await AddAsync(import.Profiles, $"{CountedConverter.Of(import.Profiles.Count, "profile")} imported.");
            Problems = import.Problems.Select(p => p.ToString()).ToList();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Problems = [ex.Message];
            Message = "Nothing was imported.";
        }
    }

    private async Task AddAsync(IReadOnlyList<QualityProfile> added, string text)
    {
        await ChangeAsync(q => q with { Profiles = [.. q.Profiles, .. added] });
        Selected = Profiles.FirstOrDefault(p => p.Profile.Id == added[0].Id) ?? Selected;
        Message = text;
    }

    private List<string> Names() => Profiles.Select(p => p.Name).ToList();
}
