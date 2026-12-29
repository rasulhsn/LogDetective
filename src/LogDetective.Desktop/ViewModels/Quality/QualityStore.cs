using CommunityToolkit.Mvvm.ComponentModel;
using LogDetective.Application.Quality;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Desktop.ViewModels.Quality;

public enum QualitySection
{
    Overview = 0,
    Findings,
    Categories,
    Services,
    Schema,
    Security,
    Volume,
    Recommendations,
    Compare,
    Profiles,
}

/// <summary>Which rules the findings list shows. Null means all.</summary>
public sealed record FindingFilter(QualitySeverity? Severity = null, QualityCategory? Category = null, string? Service = null, string? RuleId = null, bool OnlyFindings = true);

/// <summary>The current result, shared by all sections of the log quality page, and the way from one section to another.</summary>
public sealed partial class QualityStore(WorkspaceSession session, LogQualityAnalyzer analyzer) : ObservableObject
{
    private readonly Debounce _save = new(TimeSpan.FromMilliseconds(600));
    private QualityViewPreferences? _unsaved;

    public QualityAnalysis? Analysis { get; private set; }

    /// <summary>The profile that judged <see cref="Analysis"/>.</summary>
    public QualityProfile Profile { get; private set; } = QualityProfiles.General;

    /// <summary>What was analyzed. Null for a saved result.</summary>
    public QualityRequest? Request { get; private set; }

    /// <summary>More records follow.</summary>
    public bool IsPreview { get; private set; }

    public IReadOnlyDictionary<string, QualityRuleInfo> Rules => analyzer.Infos;

    public event EventHandler? Changed;

    /// <summary>A section asks for another one, with what it should show.</summary>
    public event Action<QualitySection, object?>? Requested;

    /// <summary>The library whose code examples are shown. Null: the first one that the logs point to.</summary>
    [ObservableProperty] private string? framework;

    public string FrameworkInUse => Framework ?? Analysis?.Frameworks.FirstOrDefault() ?? FrameworkHints.Microsoft;

    public void Show(QualityAnalysis analysis, QualityProfile profile, QualityRequest? request, bool isPreview)
    {
        (Analysis, Profile, Request, IsPreview) = (analysis, profile, request, isPreview);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        (Analysis, Request, IsPreview) = (null, null, false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Open(QualitySection section, object? target = null) => Requested?.Invoke(section, target);

    // ---- What the user last chose ------------------------------------------------------------------------------

    public QualityViewPreferences Preferences => _unsaved ?? session.Current?.View.Quality ?? new QualityViewPreferences();

    /// <summary>Remembers a choice. Dragging a border changes it many times a second, so it is stored a moment later.</summary>
    public void Remember(Func<QualityViewPreferences, QualityViewPreferences> change)
    {
        if (session.Current is not { } workspace || change(Preferences) is var changed && changed == Preferences)
        {
            return;
        }

        _unsaved = changed;
        _save.Run(async () =>
        {
            if (_unsaved is { } latest && session.Current?.Id == workspace.Id)
            {
                await session.UpdateAsync(w => w with { View = w.View with { Quality = latest } });
            }

            _unsaved = null;
        });
    }
}

/// <summary>One part of the log quality page. It is filled when it is shown, not with every new result.</summary>
public abstract partial class QualitySectionViewModel : ObservableObject
{
    private bool _isFilled;

    protected QualitySectionViewModel(QualityStore store)
    {
        Store = store;
        store.Changed += (_, _) =>
        {
            _isFilled = false;
            if (IsShown)
            {
                Fill();
            }
        };
    }

    public QualityStore Store { get; }

    public abstract QualitySection Section { get; }

    public abstract string Title { get; }

    public abstract string Icon { get; }

    public abstract string Hint { get; }

    /// <summary>False for sections that are useful before the first analysis.</summary>
    public virtual bool NeedsResult => true;

    /// <summary>A number next to the name, for example how many findings there are.</summary>
    [ObservableProperty] private string? badge;

    public bool IsShown { get; private set; }

    protected virtual double StandardDetailWidth => 400;

    /// <summary>Width of the details next to the list. It is remembered for each section.</summary>
    public double DetailWidth
    {
        get => Math.Clamp(Store.Preferences.DetailWidths.TryGetValue(Section.ToString(), out var width) ? width : StandardDetailWidth, 240, 1200);
        set
        {
            if (Math.Abs(value - DetailWidth) >= 1)
            {
                Store.Remember(p => p with { DetailWidths = new Dictionary<string, double>(p.DetailWidths) { [Section.ToString()] = Math.Round(value) } });
                OnPropertyChanged();
            }
        }
    }

    /// <param name="target">What another section wants to see here.</param>
    public void Enter(object? target)
    {
        IsShown = true;
        Fill();
        if (target is not null)
        {
            Open(target);
        }
    }

    public void Leave() => IsShown = false;

    /// <summary>Shows the current result. Called again for every preview, so a selection must survive it.</summary>
    protected abstract void Show(QualityAnalysis analysis);

    protected virtual void Open(object target)
    {
    }

    private void Fill()
    {
        if (!_isFilled && Store.Analysis is { } analysis)
        {
            _isFilled = true;
            Show(analysis);
        }
    }
}
