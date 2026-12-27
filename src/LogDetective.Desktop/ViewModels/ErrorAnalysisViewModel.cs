using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.ErrorAnalysis;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Analysis;
using LogDetective.Domain.Errors;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Desktop.ViewModels;

public sealed partial class ErrorGroupItem(ErrorGroup group, bool isIgnored, bool isBookmarked) : ObservableObject
{
    public ErrorGroup Group { get; } = group;

    [ObservableProperty]
    private bool isIgnored = isIgnored;

    [ObservableProperty]
    private bool isBookmarked = isBookmarked;

    public long MaxTrend => Group.Trend.Count == 0 ? 0 : Group.Trend.Max(t => t.Value);

    public string Services => Group.AffectedServices.Count == 0 ? "—" : string.Join(", ", Group.AffectedServices);

    public string Hosts => Group.AffectedHosts.Count == 0 ? "—" : string.Join(", ", Group.AffectedHosts);
}

/// <summary>Error grouping over the current explorer results (FR-073..078, section 17).</summary>
public sealed partial class ErrorAnalysisViewModel(
    ResultsStore results,
    WorkspaceSession session,
    ErrorAnalysisOptions options,
    NavigationService navigation,
    IDialogService dialogs) : ObservableObject, INavigationAware
{
    private ErrorGroupAccumulator? _accumulator;
    private int _analyzedVersion = -1;
    private int _analyzedCount = -1;

    public ObservableCollection<ErrorGroupItem> Groups { get; } = [];

    public ObservableCollection<LogEntry> GroupRecords { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private ErrorGroupItem? selectedGroup;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail))]
    private LogEntry? selectedRecord;

    public LogDetailViewModel? Detail => SelectedRecord is null ? null : new LogDetailViewModel(SelectedRecord, SelectedRecord.SourceId);

    public bool HasSelection => SelectedGroup is not null;

    [ObservableProperty]
    private bool hideIgnored = true;

    [ObservableProperty]
    private bool isAnalyzing;

    [ObservableProperty]
    private string summary = "Run a search in the Log Explorer, then analyse its errors here.";

    [ObservableProperty]
    private string accuracyText = string.Empty;

    [ObservableProperty]
    private string? recordsNote;

    public void OnNavigatedTo()
    {
        if (results.Version != _analyzedVersion || results.Entries.Count != _analyzedCount)
        {
            AnalyzeCommand.Execute(null);
        }
    }

    [RelayCommand]
    private async Task AnalyzeAsync()
    {
        var snapshot = results.Entries.ToArray();
        _analyzedVersion = results.Version;
        _analyzedCount = snapshot.Length;
        IsAnalyzing = true;
        try
        {
            var accumulator = new ErrorGroupAccumulator(options);
            var groups = await Task.Run(() =>
            {
                accumulator.AddRange(snapshot);
                return accumulator.Snapshot();
            });
            _accumulator = accumulator;

            AccuracyText = results.Accuracy switch
            {
                ResultAccuracy.ExactLocal => $"Exact for the {snapshot.Length:N0} records in the current results.",
                _ => $"Partial: {results.AccuracyReason ?? "the results are incomplete."} Counts cover the {snapshot.Length:N0} records received.",
            };
            Summary = $"{CountedConverter.Of(accumulator.ErrorRecordCount, "error record")} in {CountedConverter.Of(groups.Count, "group")}.";
            Rebuild(groups);
        }
        finally
        {
            IsAnalyzing = false;
        }
    }

    partial void OnHideIgnoredChanged(bool value)
    {
        if (_accumulator is not null)
        {
            Rebuild(_accumulator.Snapshot());
        }
    }

    partial void OnSelectedGroupChanged(ErrorGroupItem? value)
    {
        GroupRecords.Clear();
        SelectedRecord = null;
        if (value is null || _accumulator is null)
        {
            RecordsNote = null;
            return;
        }

        foreach (var record in _accumulator.GetRecords(value.Group.Fingerprint))
        {
            GroupRecords.Add(record);
        }

        SelectedRecord = GroupRecords.FirstOrDefault();
        RecordsNote = _accumulator.IsTruncated(value.Group.Fingerprint)
            ? $"Showing the first {GroupRecords.Count:N0} of {value.Group.Count:N0} records."
            : $"{CountedConverter.Of(GroupRecords.Count, "record")}.";
    }

    [RelayCommand]
    private async Task ToggleIgnoreAsync(ErrorGroupItem? item)
    {
        if ((item ?? SelectedGroup) is not { } target)
        {
            return;
        }

        // Ignoring only hides the group in this workspace; records are never modified (FR-078).
        target.IsIgnored = !target.IsIgnored;
        await session.SetIgnoredAsync(target.Group.Fingerprint, target.IsIgnored);
        if (HideIgnored && target.IsIgnored)
        {
            Groups.Remove(target);
        }
    }

    [RelayCommand]
    private async Task BookmarkGroupAsync(ErrorGroupItem? item)
    {
        if ((item ?? SelectedGroup) is not { } target || target.IsBookmarked)
        {
            return;
        }

        await session.AddBookmarkAsync(new Bookmark
        {
            Id = Guid.NewGuid().ToString("N"),
            Kind = BookmarkKind.ErrorGroup,
            Target = target.Group.Fingerprint,
            Title = target.Group.DisplayName,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        target.IsBookmarked = true;
    }

    [RelayCommand]
    private Task ExportGroupAsync() =>
        SelectedGroup is null
            ? Task.CompletedTask
            : navigation.NavigateTo<LogExplorerViewModel>().ExportAsync(GroupRecords.ToArray(), "error group");

    [RelayCommand]
    private void CopyStack() => UiDispatcher.Copy(Detail?.ExceptionText ?? SelectedRecord?.RawRecord);

    [RelayCommand]
    private async Task TraceIdentifierAsync(string? identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return;
        }

        var correlation = navigation.NavigateTo<CorrelationViewModel>();
        await correlation.SearchForAsync(identifier);
    }

    public void SelectFingerprint(string fingerprint)
    {
        var match = Groups.FirstOrDefault(g => g.Group.Fingerprint == fingerprint);
        if (match is null)
        {
            dialogs.ShowInfo("Error group", "This error group does not occur in the current results.");
            return;
        }

        SelectedGroup = match;
    }

    private void Rebuild(IReadOnlyList<ErrorGroup> groups)
    {
        var ignored = session.Current?.IgnoredErrorFingerprints.ToHashSet() ?? [];
        var bookmarked = session.Bookmarks.Where(b => b.Kind == BookmarkKind.ErrorGroup).Select(b => b.Target).ToHashSet();
        var selected = SelectedGroup?.Group.Fingerprint;

        Groups.Clear();
        foreach (var group in groups)
        {
            var isIgnored = ignored.Contains(group.Fingerprint);
            if (HideIgnored && isIgnored)
            {
                continue;
            }

            Groups.Add(new ErrorGroupItem(group, isIgnored, bookmarked.Contains(group.Fingerprint)));
        }

        SelectedGroup = Groups.FirstOrDefault(g => g.Group.Fingerprint == selected) ?? Groups.FirstOrDefault();
    }
}
