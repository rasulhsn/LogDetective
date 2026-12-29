using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Quality;
using LogDetective.Application.Reporting;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.Controls.Charts;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Sources;
using Microsoft.Extensions.Logging;

namespace LogDetective.Desktop.ViewModels.Quality;

public enum QualityCompareKind
{
    Results = 0,
    Sources,
    Periods,
    Services,
    Versions,
}

public sealed record QualityCompareOption(QualityCompareKind Kind, string Name, string Help);

/// <summary>A result that can be compared: the current one or a saved one.</summary>
/// <param name="Info">Null for the result on the page.</param>
public sealed record ResultChoice(string Name, QualitySnapshotInfo? Info)
{
    public override string ToString() => Name;
}

public sealed partial class SnapshotRow(QualitySnapshotInfo info) : ObservableObject
{
    public QualitySnapshotInfo Info => info;

    public string Saved => QualityFormat.Time(info.SavedAt);

    public string Score => info.Score is null ? "no score" : $"{QualityFormat.Score(info.Score)} ({QualityNames.Of(info.Grade)})";

    public string Size => Application.Common.ByteText.Format(info.Size);

    [ObservableProperty] private bool isMarked;
}

public sealed record RuleChangeRow(RuleChange Change)
{
    public string Name => QualityReportBuilder.NameOf(Change.Kind);

    public StatusKind Kind => Change.Kind switch
    {
        RuleChangeKind.New or RuleChangeKind.Worse => StatusKind.Error,
        RuleChangeKind.Resolved or RuleChangeKind.Better => StatusKind.Success,
        RuleChangeKind.NoLongerChecked => StatusKind.Warning,
        _ => StatusKind.Neutral,
    };

    public RuleChangeKind Order => Change.Kind;

    public string Category => QualityNames.Of(Change.Category);

    public string Before => Text(Change.Before);

    public string After => Text(Change.After);

    public string Points => QualityFormat.Change(Change.PointsChange);

    public string Remark => Change.IsComparable ? string.Empty : "The rule was changed between the results";

    private static string Text(RuleOutcome? o) => o is null ? "—" : o.Status is RuleStatus.Finding or RuleStatus.Passed ? $"{QualityFormat.Percent(o.Share)} of {o.Applicable:N0}" : QualityNames.Of(o.Status).ToLowerInvariant();
}

/// <summary>A number of both results side by side.</summary>
public sealed record ComparedNumber(string Name, string Before, string After, string Change, StatusKind Kind);

/// <summary>Compares two parts of the logs or two results, and manages the saved results.</summary>
public sealed partial class QualityCompareViewModel : QualitySectionViewModel
{
    private const string CurrentResult = "Result on this page";

    private readonly LogQualityAnalyzer _analyzer;
    private readonly IQualitySnapshotStore _snapshots;
    private readonly WorkspaceSession _session;
    private readonly QualityScopeViewModel _scope;
    private readonly IDialogService _dialogs;
    private readonly TimeProvider _time;
    private readonly ILogger<QualityCompareViewModel> _logger;
    private readonly LatestRequest _listing = new();
    private bool _isLoading;

    public QualityCompareViewModel(
        QualityStore store, LogQualityAnalyzer analyzer, IQualitySnapshotStore snapshots, WorkspaceSession session, QualityScopeViewModel scope, IDialogService dialogs, TimeProvider time,
        ILogger<QualityCompareViewModel> logger) : base(store)
    {
        _analyzer = analyzer;
        _snapshots = snapshots;
        _session = session;
        _scope = scope;
        _dialogs = dialogs;
        _time = time;
        _logger = logger;
        selectedKind = Kinds[0];
        session.WorkspaceSwitched += (_, _) =>
        {
            Comparison = null;
            _ = LoadAsync();
        };
        store.Changed += (_, _) => UpdateChoices();
        _ = LoadAsync();
    }

    public override QualitySection Section => QualitySection.Compare;

    public override string Title => "Compare";

    public override string Icon => Icons.Compare;

    public override string Hint => "Before and after, or two parts of the logs";

    /// <summary>Saved results can be compared without an analysis.</summary>
    public override bool NeedsResult => false;

    protected override double StandardDetailWidth => 320;

    public IReadOnlyList<QualityCompareOption> Kinds { get; } =
    [
        new(QualityCompareKind.Results, "Two results", "The result on this page or saved ones, for example before and after a change."),
        new(QualityCompareKind.Sources, "Two sources", "Analyzes both sources with the chosen profile and way of reading."),
        new(QualityCompareKind.Periods, "Two periods", "Analyzes the chosen records in two periods."),
        new(QualityCompareKind.Services, "Two services", "Analyzes the records of two services."),
        new(QualityCompareKind.Versions, "Two application versions", "Analyzes the records of two versions. The records need a field with the version, such as service.version."),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsResults), nameof(IsSources), nameof(IsPeriods), nameof(IsServices), nameof(IsVersions))]
    private QualityCompareOption selectedKind;

    public bool IsResults => SelectedKind.Kind == QualityCompareKind.Results;

    public bool IsSources => SelectedKind.Kind == QualityCompareKind.Sources;

    public bool IsPeriods => SelectedKind.Kind == QualityCompareKind.Periods;

    public bool IsServices => SelectedKind.Kind == QualityCompareKind.Services;

    public bool IsVersions => SelectedKind.Kind == QualityCompareKind.Versions;

    [ObservableProperty] private IReadOnlyList<ResultChoice> results = [];
    [ObservableProperty] private ResultChoice? firstResult;
    [ObservableProperty] private ResultChoice? secondResult;

    [ObservableProperty] private IReadOnlyList<SourceItem> sources = [];
    [ObservableProperty] private SourceItem? firstSource;
    [ObservableProperty] private SourceItem? secondSource;

    [ObservableProperty] private IReadOnlyList<string> services = [];
    [ObservableProperty] private string firstService = string.Empty;
    [ObservableProperty] private string secondService = string.Empty;
    [ObservableProperty] private string firstVersion = string.Empty;
    [ObservableProperty] private string secondVersion = string.Empty;
    [ObservableProperty] private string firstFrom = string.Empty;
    [ObservableProperty] private string firstTo = string.Empty;
    [ObservableProperty] private string secondFrom = string.Empty;
    [ObservableProperty] private string secondTo = string.Empty;

    [ObservableProperty] private bool isRunning;
    [ObservableProperty] private string status = string.Empty;
    [ObservableProperty] private StatusKind statusKind;

    [ObservableProperty] private QualityComparison? comparison;
    [ObservableProperty] private string beforeName = string.Empty;
    [ObservableProperty] private string afterName = string.Empty;
    [ObservableProperty] private IReadOnlyList<ComparedNumber> numbers = [];
    [ObservableProperty] private IReadOnlyList<ChangeItem> categories = [];
    [ObservableProperty] private IReadOnlyList<string> warnings = [];

    public BatchObservableCollection<RuleChangeRow> Changes { get; } = [];

    /// <summary>The periods that were filled in for the last result.</summary>
    private (string FirstFrom, string FirstTo, string SecondFrom, string SecondTo) _suggested;

    protected override void Show(QualityAnalysis analysis)
    {
        Sources = _session.Sources.ToList();
        Services = analysis.Services.Where(s => s.IsNamed).Select(s => s.Service).ToList();
        var entered = (FirstFrom, FirstTo, SecondFrom, SecondTo);
        if ((entered == _suggested || entered == ("", "", "", "")) && analysis.Volume is { First: { } first, Last: { } last })
        {
            // Two halves are a start that always works and shows the format. Periods that the user entered stay.
            var middle = first + ((last - first) / 2);
            _suggested = (FirstFrom, FirstTo, SecondFrom, SecondTo) = (QualityFormat.Time(first), QualityFormat.Time(middle), QualityFormat.Time(middle), QualityFormat.Time(last.AddSeconds(1)));
        }
    }

    protected override void Open(object target)
    {
        if (target is QualityCompareKind kind)
        {
            SelectedKind = Kinds.First(k => k.Kind == kind);
        }
    }

    // ---- Comparing ---------------------------------------------------------------------------------------------

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task CompareAsync(CancellationToken cancellationToken)
    {
        IsRunning = true;
        try
        {
            QualityAnalysis before, after;
            if (IsResults)
            {
                if (FirstResult is null || SecondResult is null || FirstResult == SecondResult)
                {
                    throw new FormatException("Choose two different results. Save the result on this page to compare it with a later one.");
                }

                SetStatus("Loading the results…", StatusKind.Running);
                (before, after) = (await LoadAsync(FirstResult, cancellationToken), await LoadAsync(SecondResult, cancellationToken));
                (BeforeName, AfterName) = (FirstResult.Name, SecondResult.Name);
            }
            else
            {
                var (first, second) = Parts(_scope.Build(QualityProfiles.Selected(_session.Workspace.Quality)));
                (BeforeName, AfterName) = (first.Description, second.Description);
                before = await AnalyzeAsync(first, "first", cancellationToken);
                after = await AnalyzeAsync(second, "second", cancellationToken);
            }

            Display(QualityComparer.Compare(before, after, differByIntent: !IsResults));
            SetStatus($"{CountedConverter.Of(Changes.Count, "rule")} with a difference or a finding.", StatusKind.Success);
        }
        catch (OperationCanceledException)
        {
            SetStatus("The comparison was cancelled.", StatusKind.Warning);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException)
        {
            SetStatus(ex.Message, StatusKind.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Comparison failed");
            SetStatus("The comparison failed. Details are in the diagnostic log.", StatusKind.Error);
        }
        finally
        {
            IsRunning = false;
        }
    }

    private async Task<QualityAnalysis> AnalyzeAsync(QualityRequest request, string which, CancellationToken cancellationToken)
    {
        var progress = new Progress<QualityProgress>(p =>
        {
            if (IsRunning)
            {
                SetStatus($"Analyzing the {which} part: {p.RecordsAnalyzed:N0} records…", StatusKind.Running);
            }
        });
        SetStatus($"Analyzing the {which} part…", StatusKind.Running);
        var analysis = await Task.Run(() => _analyzer.AnalyzeAsync(request, progress, cancellationToken), CancellationToken.None);

        // Half a result would look like an improvement.
        cancellationToken.ThrowIfCancellationRequested();
        return analysis.Records > 0 ? analysis : throw new FormatException($"There are no records for '{request.Description}'.{(analysis.Limitations.Count > 0 ? " " + analysis.Limitations[0] : string.Empty)}");
    }

    /// <summary>The same request twice, different only in what is compared.</summary>
    private (QualityRequest First, QualityRequest Second) Parts(QualityRequest request)
    {
        if (request.Mode == QualityMode.Continuous)
        {
            throw new FormatException("A live tail has no two parts to compare. Choose sources or loaded records as the scope.");
        }

        switch (SelectedKind.Kind)
        {
            case QualityCompareKind.Sources:
                if (FirstSource is null || SecondSource is null || FirstSource == SecondSource)
                {
                    throw new FormatException("Choose two different sources.");
                }

                return (Of(FirstSource.Source), Of(SecondSource.Source));
            case QualityCompareKind.Services:
                Require(FirstService, SecondService, "services");
                return (request with { Service = FirstService.Trim(), Description = "Service " + FirstService.Trim() }, request with { Service = SecondService.Trim(), Description = "Service " + SecondService.Trim() });
            case QualityCompareKind.Versions:
                Require(FirstVersion, SecondVersion, "versions");
                return (request with { Version = FirstVersion.Trim(), Description = "Version " + FirstVersion.Trim() }, request with { Version = SecondVersion.Trim(), Description = "Version " + SecondVersion.Trim() });
            default:
                return (Between(FirstFrom, FirstTo, "first"), Between(SecondFrom, SecondTo, "second"));
        }

        QualityRequest Of(LogSource source) => request.Records is { } records
            ? request with { Records = records.Where(r => r.SourceId == source.Id).ToList(), Description = source.Name }
            : request with { Sources = [source], Description = source.Name };

        QualityRequest Between(string fromText, string toText, string which)
        {
            var (from, to) = (QualityScopeViewModel.ParseTime(fromText, $"start of the {which} period"), QualityScopeViewModel.ParseTime(toText, $"end of the {which} period"));
            if (from is null || to is null || from >= to)
            {
                throw new FormatException($"Enter a start and a later end for the {which} period.");
            }

            // The end does not belong to the period, so a record between two periods that touch is counted once.
            var description = QualityFormat.Period(from, to);
            return request.Records is { } records
                ? request with { Records = records.Where(r => r.Timestamp >= from && r.Timestamp < to).ToList(), Description = description }
                : request with { Query = request.Query with { From = from, To = to.Value.AddTicks(-1) }, Description = description };
        }

        static void Require(string first, string second, string what)
        {
            if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second) || first.Trim().Equals(second.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new FormatException($"Enter two different {what}.");
            }
        }
    }

    private void Display(QualityComparison result)
    {
        Comparison = result;
        Warnings = result.Warnings;
        var (a, b) = (result.Before, result.After);
        Numbers =
        [
            new("Score", ScoreOf(a), ScoreOf(b), result.ScoreChange is { } change ? QualityFormat.Change(change) : "—", Judge(result.ScoreChange ?? 0)),
            new("Coverage", QualityFormat.Percent(a.Score.Coverage), QualityFormat.Percent(b.Score.Coverage), QualityFormat.Change(result.CoverageChange * 100) + " points", StatusKind.Neutral),
            Count("Critical findings", a.Score.Critical, b.Score.Critical, isBad: true),
            Count("Findings", a.Score.Findings, b.Score.Findings, isBad: true),
            Count("Rules that count", a.Score.Scored, b.Score.Scored, isBad: false),
            Count("Checks that were not possible", a.Score.Unavailable, b.Score.Unavailable, isBad: false),
            Count("Records", a.Records, b.Records, isBad: false),
        ];
        Categories = result.Categories.Where(c => (c.Before ?? c.After) is not null).Select(c => new ChangeItem(QualityNames.Of(c.Category), c.Before, c.After,
            $"{QualityFormat.Score(c.Before)} → {QualityFormat.Score(c.After)}{(c.Difference is { } d ? $" ({QualityFormat.Change(d)})" : string.Empty)}")).ToList();
        Changes.ReplaceWith(result.Rules.Select(r => new RuleChangeRow(r)));

        static string ScoreOf(QualityAnalysis analysis) => analysis.Score.Value is null ? "no score" : $"{QualityFormat.Score(analysis.Score.Value)} ({QualityNames.Of(analysis.Score.Grade)})";

        static StatusKind Judge(double better) => better > 0.5 ? StatusKind.Success : better < -0.5 ? StatusKind.Error : StatusKind.Neutral;

        static ComparedNumber Count(string name, long before, long after, bool isBad) =>
            new(name, before.ToString("N0"), after.ToString("N0"), after == before ? "±0" : (after - before).ToString("+#,0;−#,0"), isBad ? Judge(before - after) : StatusKind.Neutral);
    }

    public string CountText(RuleChangeKind kind) => (Comparison?.CountOf(kind) ?? 0).ToString("N0");

    public string NewCount => CountText(RuleChangeKind.New);

    public string WorseCount => CountText(RuleChangeKind.Worse);

    public string BetterCount => CountText(RuleChangeKind.Better);

    public string ResolvedCount => CountText(RuleChangeKind.Resolved);

    partial void OnComparisonChanged(QualityComparison? value)
    {
        foreach (var name in new[] { nameof(NewCount), nameof(WorseCount), nameof(BetterCount), nameof(ResolvedCount) })
        {
            OnPropertyChanged(name);
        }
    }

    [RelayCommand]
    private void OpenChange(RuleChangeRow? row)
    {
        if (row is not null && Store.Analysis is not null)
        {
            Store.Open(QualitySection.Findings, new FindingFilter(RuleId: row.Change.RuleId, OnlyFindings: false));
        }
    }

    // ---- Saved results -----------------------------------------------------------------------------------------

    public BatchObservableCollection<SnapshotRow> Saved { get; } = [];

    [ObservableProperty] private SnapshotRow? selectedSaved;
    [ObservableProperty] private string maxCount = "50";
    [ObservableProperty] private string maxDays = "0";
    [ObservableProperty] private string? savedMessage;

    /// <summary>Completes when the list is up to date.</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    private Task LoadAsync() => Loading = LoadListAsync();

    private async Task LoadListAsync()
    {
        if (_session.Current is not { } workspace)
        {
            return;
        }

        try
        {
            var token = _listing.Next();
            await _snapshots.DeleteExpiredAsync(workspace.Id, workspace.Quality.Retention, _time.GetUtcNow(), token);
            var list = await _snapshots.ListAsync(workspace.Id, token);
            token.ThrowIfCancellationRequested();
            Saved.ReplaceWith(list.Select(i => new SnapshotRow(i)));
            (MaxCount, MaxDays) = (workspace.Quality.Retention.MaxCount.ToString(), workspace.Quality.Retention.MaxDays.ToString());
            UpdateChoices();
        }
        catch (OperationCanceledException)
        {
            // A newer list is on its way.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Saved quality results could not be listed");
            SavedMessage = "The saved results could not be read. Details are in the diagnostic log.";
        }
    }

    private void UpdateChoices()
    {
        if (_isLoading)
        {
            return;
        }

        _isLoading = true;
        var (first, second) = (FirstResult, SecondResult);
        List<ResultChoice> choices = [];
        if (Store.Analysis is not null && !Store.IsPreview)
        {
            choices.Add(new(CurrentResult, null));
        }

        choices.AddRange(Saved.Select(s => new ResultChoice($"{s.Info.Name}, {s.Saved}", s.Info)));
        Results = choices;
        SecondResult = choices.Find(c => c == second) ?? choices.FirstOrDefault();
        FirstResult = choices.Find(c => c == first) ?? choices.Skip(1).FirstOrDefault();
        _isLoading = false;
    }

    private async Task<QualityAnalysis> LoadAsync(ResultChoice choice, CancellationToken cancellationToken) =>
        choice.Info is null
            ? Store.Analysis ?? throw new FormatException("There is no result on this page.")
            : (await Task.Run(() => _snapshots.GetAsync(choice.Info.Id, cancellationToken), cancellationToken))?.Analysis ?? throw new FormatException($"'{choice.Name}' was deleted in the meantime.");

    [RelayCommand]
    private async Task SaveCurrentAsync()
    {
        if (Store.Analysis is not { } analysis || Store.IsPreview)
        {
            SavedMessage = "There is no finished result to save. Run an analysis first.";
            return;
        }

        if (_dialogs.Prompt("Save result", "Name of this result:", $"{analysis.Scope.Description}, {_time.GetLocalNow():yyyy-MM-dd HH:mm}") is not { } name || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        await GuardAsync("The result was not saved.", async () =>
        {
            var workspace = _session.Workspace;
            var snapshot = QualitySnapshot.Create(name, analysis, _time.GetUtcNow());
            var deleted = await Task.Run(() => _snapshots.SaveAsync(workspace.Id, snapshot, workspace.Quality.Retention, CancellationToken.None));
            await LoadAsync();
            SavedMessage = $"Saved: {snapshot.Name}.{(deleted > 0 ? $" {CountedConverter.Of(deleted, "older result")} deleted, as set below." : string.Empty)}";
        });
    }

    [RelayCommand]
    private async Task DeleteMarkedAsync()
    {
        var marked = Saved.Where(s => s.IsMarked).ToList();
        if (marked.Count == 0 && SelectedSaved is { } one)
        {
            marked.Add(one);
        }

        if (marked.Count == 0 || !_dialogs.Confirm("Delete saved results", $"Delete {(marked.Count == 1 ? $"'{marked[0].Info.Name}'" : CountedConverter.Of(marked.Count, "saved result"))}? This cannot be undone. The logs are not touched."))
        {
            return;
        }

        await GuardAsync("The results were not deleted.", async () =>
        {
            await _snapshots.DeleteAsync(marked.Select(m => m.Info.Id).ToList(), CancellationToken.None);
            await LoadAsync();
            SavedMessage = $"{CountedConverter.Of(marked.Count, "result")} deleted.";
        });
    }

    /// <summary>Shows a saved result on all sections of the page.</summary>
    [RelayCommand]
    private async Task ShowSavedAsync(SnapshotRow? row)
    {
        if ((row ?? SelectedSaved) is not { } saved)
        {
            return;
        }

        await GuardAsync("The result was not opened.", async () =>
        {
            var snapshot = await Task.Run(() => _snapshots.GetAsync(saved.Info.Id, CancellationToken.None)) ?? throw new InvalidDataException("It was deleted in the meantime.");
            var profile = QualityProfiles.Find(_session.Workspace.Quality, snapshot.Analysis.ProfileId) ?? QualityProfiles.General;
            Store.Show(snapshot.Analysis with { Scope = snapshot.Analysis.Scope with { Description = $"{snapshot.Name} (saved {saved.Saved}): {snapshot.Analysis.Scope.Description}" } }, profile, null, isPreview: false);
            Store.Open(QualitySection.Overview);
        });
    }

    [RelayCommand]
    private async Task SaveRetentionAsync()
    {
        if (!int.TryParse(MaxCount, out var count) || !int.TryParse(MaxDays, out var days) || count is < 1 or > 1000 || days is < 0 or > 36_500)
        {
            SavedMessage = "Enter 1 to 1,000 results and 0 or more days.";
            return;
        }

        var retention = new SnapshotRetention(count, days);
        var tooMany = Saved.Where((s, i) => i >= count || (days > 0 && s.Info.SavedAt < _time.GetUtcNow().AddDays(-days))).Count();
        if (tooMany > 0 && !_dialogs.Confirm("Keep fewer results", $"This deletes {CountedConverter.Of(tooMany, "saved result")} now. Continue?"))
        {
            return;
        }

        await GuardAsync("The setting was not saved.", async () =>
        {
            await _session.UpdateAsync(w => w with { Quality = w.Quality with { Retention = retention } });
            await LoadAsync();
            SavedMessage = "Saved.";
        });
    }

    private async Task GuardAsync(string failure, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (InvalidDataException ex)
        {
            SavedMessage = $"{failure} {ex.Message}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Working with saved quality results failed");
            SavedMessage = $"{failure} Details are in the diagnostic log.";
        }
    }

    private void SetStatus(string message, StatusKind kind)
    {
        Status = message;
        StatusKind = kind;
    }
}
