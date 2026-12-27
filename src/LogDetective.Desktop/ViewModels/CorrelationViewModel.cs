using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Correlation;
using LogDetective.Application.Queries;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Correlation;
using LogDetective.Domain.Logs;

namespace LogDetective.Desktop.ViewModels;

public sealed record CorrelationRow(CorrelationMatch Match, string SourceName, bool IsAnchor = false)
{
    public LogEntry Entry => Match.Entry;

    public string MatchText => IsAnchor ? "Selected record" : Match.Kind switch
    {
        CorrelationMatchKind.ExactTraceId => "Exact · Trace ID",
        CorrelationMatchKind.ExactCorrelationId => "Exact · Correlation ID",
        CorrelationMatchKind.ExactSpanId => "Exact · Span ID",
        CorrelationMatchKind.ConfiguredMapping => $"Exact · {Match.MatchedField}",
        _ => "Heuristic · time/service (unconfirmed)",
    };

    public bool IsHeuristic => Match.Kind == CorrelationMatchKind.Heuristic;
}

/// <summary>Correlation explorer (FR-066..072): identifier search across sources and a chronological timeline.</summary>
public sealed partial class CorrelationViewModel(
    CorrelationService correlation,
    CorrelationEngine engine,
    WorkspaceSession session,
    SettingsState settings) : ObservableObject, IRunnablePage
{
    public ObservableCollection<CorrelationRow> Timeline { get; } = [];

    public ObservableCollection<CorrelationRow> Undated { get; } = [];

    public ObservableCollection<ServiceSummary> Services { get; } = [];

    public ObservableCollection<string> SourceNotes { get; } = [];

    public IReadOnlyList<TimeRangeOption> TimeRanges { get; } =
        QueryDefinitionMapper.RelativeRanges.Where(r => r.Key != "custom").Select(r => new TimeRangeOption(r.Key, r.DisplayName)).ToList();

    [ObservableProperty]
    private string? identifier;

    [ObservableProperty]
    private string selectedTimeRange = "all";

    [ObservableProperty]
    private bool isSearching;

    [ObservableProperty]
    private string status = "Enter a Correlation ID, Trace ID or Span ID to follow it across the selected sources.";

    [ObservableProperty]
    private string? heading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail))]
    private CorrelationRow? selectedRow;

    public LogDetailViewModel? Detail => SelectedRow is null ? null : new LogDetailViewModel(SelectedRow.Entry, SelectedRow.SourceName);

    public async Task SearchForAsync(string id)
    {
        Identifier = id;
        await SearchCommand.ExecuteAsync(null);
    }

    ICommand IRunnablePage.RunPage => SearchCommand;

    ICommand IRunnablePage.CancelPage => SearchCancelCommand;

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task SearchAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Identifier))
        {
            Status = "Enter an identifier first.";
            return;
        }

        var sources = session.SelectedSources;
        if (sources.Count == 0)
        {
            Status = "No source is selected in the sidebar.";
            return;
        }

        Clear();
        IsSearching = true;
        Heading = $"Identifier “{Identifier.Trim()}”";
        Status = $"Searching {CountedConverter.Of(sources.Count, "source")}…";
        try
        {
            var from = QueryDefinitionMapper.ParseRelativeRange(SelectedTimeRange) is { } range ? DateTimeOffset.UtcNow - range : (DateTimeOffset?)null;
            var progress = new Progress<long>(n => Status = $"Searching {CountedConverter.Of(sources.Count, "source")}… {n:N0} matches so far");
            var result = await correlation.SearchAsync(sources, Identifier, from, null, settings.Current.MaxResults, progress, ct);

            Fill(result.Timeline, null);
            foreach (var outcome in result.SourceOutcomes)
            {
                switch (outcome)
                {
                    case SourceFailed failed:
                        SourceNotes.Add($"{failed.SourceName}: failed ({failed.Category}) — {failed.Message}");
                        break;
                    case SourceCancelled cancelled:
                        SourceNotes.Add($"{Name(cancelled.SourceId)}: cancelled");
                        break;
                }
            }

            var partial = result.Completion?.IsPartial == true ? " The search did not complete, so the timeline may be missing records." : string.Empty;
            Status = $"{CountedConverter.Of(result.MatchCount, "matching record")} across {CountedConverter.Of(Services.Count, "service")}.{partial}";
        }
        finally
        {
            IsSearching = false;
        }
    }

    /// <summary>Related records for one record, from the current results (FR-072).</summary>
    public async Task ShowRelatedAsync(LogEntry anchor, IReadOnlyList<LogEntry> candidates)
    {
        Clear();
        Identifier = anchor.TraceId ?? anchor.CorrelationId ?? anchor.SpanId;
        Heading = $"Related to: {(anchor.Body.Length > 90 ? anchor.Body[..90] + "…" : anchor.Body)}";
        Status = "Looking for related records in the current results…";

        var related = await Task.Run(() => engine.FindRelated(anchor, candidates));
        var timeline = CorrelationEngine.BuildTimeline(related.Prepend(new CorrelationMatch(anchor, CorrelationMatchKind.ExactCorrelationId, "(selected record)")));
        Fill(timeline, anchor);

        var heuristic = related.Count(m => m.Kind == CorrelationMatchKind.Heuristic);
        Status = $"{related.Count - heuristic:N0} confirmed and {heuristic:N0} heuristic (unconfirmed) related records in the current results." +
                 (Identifier is null ? " The record has no identifier, so only heuristic matches are possible." : " Use Search to look across all selected sources.");
    }

    [RelayCommand]
    private void CopyIdentifier() => UiDispatcher.Copy(Identifier);

    private void Fill(CorrelationTimeline timeline, LogEntry? anchor)
    {
        foreach (var match in timeline.Dated)
        {
            Timeline.Add(new CorrelationRow(match, Name(match.Entry.SourceId), ReferenceEquals(match.Entry, anchor)));
        }

        foreach (var match in timeline.Undated)
        {
            Undated.Add(new CorrelationRow(match, Name(match.Entry.SourceId), ReferenceEquals(match.Entry, anchor)));
        }

        foreach (var service in timeline.Services)
        {
            Services.Add(service);
        }

        SelectedRow = Timeline.FirstOrDefault() ?? Undated.FirstOrDefault();
    }

    private void Clear()
    {
        Timeline.Clear();
        Undated.Clear();
        Services.Clear();
        SourceNotes.Clear();
        SelectedRow = null;
    }

    private string Name(string sourceId) => session.Sources.FirstOrDefault(s => s.Id == sourceId)?.Source.Name ?? sourceId;
}
