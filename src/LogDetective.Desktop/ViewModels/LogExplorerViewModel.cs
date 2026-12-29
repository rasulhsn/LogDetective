using System.Collections;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Export;
using LogDetective.Application.Masking;
using LogDetective.Application.Queries;
using LogDetective.Application.Search;
using LogDetective.Application.Sources;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels.Quality;
using LogDetective.Desktop.ViewModels.Remote;
using LogDetective.Domain.Analysis;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.Logging;

namespace LogDetective.Desktop.ViewModels;

public enum StatusKind
{
    Neutral,
    Running,
    Success,
    Warning,
    Error,
}

/// <summary>Per-source progress row shown under the search bar.</summary>
public sealed partial class SourceRunStatus : ObservableObject
{
    public required string SourceId { get; init; }

    public required string SourceName { get; init; }

    [ObservableProperty]
    private string mode = string.Empty;

    [ObservableProperty]
    private string state = "Waiting";

    [ObservableProperty]
    private long records;

    [ObservableProperty]
    private string? message;

    [ObservableProperty]
    private StatusKind kind = StatusKind.Running;

    [ObservableProperty]
    private string? planDetails;

    /// <summary>For remote sources: how much was transferred, and how fast.</summary>
    [ObservableProperty]
    private string? transfer;

    /// <summary>True when the state says how the source ended and must not be replaced by what its connection does.</summary>
    public bool IsFinished { get; private set; }

    public void Finish(string finalState, StatusKind result, string? details) => (IsFinished, State, Kind, Message) = (true, finalState, result, details);
}

/// <summary>A point in a live view where the records may not be continuous.</summary>
public sealed record ContinuityMark(DateTimeOffset Time, string Source, string Message);

public sealed record TimeRangeOption(string Key, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed partial class LogExplorerViewModel : ObservableObject, IRunnablePage
{
    private readonly QueryOrchestrator _orchestrator;
    private readonly ConnectorRegistry _connectors;
    private readonly LogExportService _exporter;
    private readonly SensitiveDataMasker _masker;
    private readonly WorkspaceSession _session;
    private readonly SettingsState _settings;
    private readonly ResultsStore _results;
    private readonly IDialogService _dialogs;
    private readonly NavigationService _navigation;
    private readonly RemoteStatusRows _remote;
    private readonly LiveRecords _live;
    private readonly ILogger<LogExplorerViewModel> _logger;

    /// <summary>Records of the current step of the tail for a listener.</summary>
    private readonly List<LogEntry> _liveBatch = [];

    private CancellationTokenSource? _tailCts;
    private PauseGate? _tailGate;

    public LogExplorerViewModel(
        QueryOrchestrator orchestrator,
        ConnectorRegistry connectors,
        LogExportService exporter,
        SensitiveDataMasker masker,
        WorkspaceSession session,
        SettingsState settings,
        ResultsStore results,
        IDialogService dialogs,
        NavigationService navigation,
        RemoteStatusRows remote,
        LiveRecords live,
        ILogger<LogExplorerViewModel> logger)
    {
        _orchestrator = orchestrator;
        _connectors = connectors;
        _exporter = exporter;
        _masker = masker;
        _session = session;
        _settings = settings;
        _results = results;
        _dialogs = dialogs;
        _navigation = navigation;
        _remote = remote;
        _live = live;
        _logger = logger;
        selectedTimeRange = settings.Current.DefaultTimeRange;
    }

    public ObservableCollection<LogEntry> Entries => _results.Entries;

    public ObservableCollection<SourceRunStatus> SourceStatuses { get; } = [];

    /// <summary>Gaps, possible duplicates and uncertain ranges of the live view, newest first.</summary>
    public ObservableCollection<ContinuityMark> ContinuityMarks { get; } = [];

    public IReadOnlyList<TimeRangeOption> TimeRanges { get; } =
        QueryDefinitionMapper.RelativeRanges.Select(r => new TimeRangeOption(r.Key, r.DisplayName)).ToList();

    public WorkspaceSession Session => _session;

    // ---- Query inputs ------------------------------------------------------------------------------------------

    [ObservableProperty]
    private string? searchText;

    [ObservableProperty]
    private bool useRegex;

    [ObservableProperty]
    private bool caseSensitive;

    [ObservableProperty]
    private string? correlationValue;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomRange))]
    private string selectedTimeRange;

    [ObservableProperty]
    private string? customFrom;

    [ObservableProperty]
    private string? customTo;

    [ObservableProperty] private bool showTrace = true;
    [ObservableProperty] private bool showDebug = true;
    [ObservableProperty] private bool showInformation = true;
    [ObservableProperty] private bool showWarning = true;
    [ObservableProperty] private bool showError = true;
    [ObservableProperty] private bool showCritical = true;
    [ObservableProperty] private bool showUnknown = true;

    [ObservableProperty]
    private bool onlyMalformed;

    public bool IsCustomRange => SelectedTimeRange == "custom";

    // ---- Output state ------------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail))]
    private LogEntry? selectedEntry;

    public LogDetailViewModel? Detail => SelectedEntry is null
        ? null
        : new LogDetailViewModel(SelectedEntry, _session.Sources.FirstOrDefault(s => s.Id == SelectedEntry.SourceId)?.Source.Name ?? SelectedEntry.SourceId, _session.Clock);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool isRunning;

    public bool IsIdle => !IsRunning && !IsTailing;

    [ObservableProperty]
    private string statusText = "Open a log file or select sources, then press Search (F5).";

    [ObservableProperty]
    private StatusKind statusKind = StatusKind.Neutral;

    [ObservableProperty]
    private string executionModeText = string.Empty;

    [ObservableProperty]
    private string? bannerText;

    [ObservableProperty]
    private StatusKind bannerKind = StatusKind.Neutral;

    [ObservableProperty]
    private long resultCount;

    [ObservableProperty]
    private string durationText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool isTailing;

    [ObservableProperty]
    private bool isTailPaused;

    // ---- Query execution ---------------------------------------------------------------------------------------

    ICommand IRunnablePage.RunPage => SearchCommand;

    ICommand IRunnablePage.CancelPage => SearchCancelCommand;

    ICommand? IRunnablePage.ExportPage => ExportAllCommand;

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task SearchAsync(CancellationToken cancellationToken)
    {
        StopTail();

        var sources = _session.SelectedSources;
        if (sources.Count == 0)
        {
            SetStatus("No source is selected. Open a file or tick a source in the sidebar.", StatusKind.Warning);
            return;
        }

        var definition = BuildDefinition();
        LogQuery query;
        try
        {
            query = BuildQuery(definition);
        }
        catch (FormatException ex)
        {
            SetStatus(ex.Message, StatusKind.Error);
            return;
        }

        var validation = LocalQueryFilter.Validate(query);
        if (validation.Count > 0)
        {
            SetStatus(string.Join(" ", validation), StatusKind.Error);
            return;
        }

        _results.Reset();
        SourceStatuses.Clear();
        ContinuityMarks.Clear();
        ResultCount = 0;
        BannerText = null;
        SelectedEntry = null;
        IsRunning = true;
        SetStatus($"Searching {CountedConverter.Of(sources.Count, "source")}…", StatusKind.Running);
        _ = RecordHistoryAsync(definition);

        var stopwatch = Stopwatch.StartNew();
        var sinceYield = Stopwatch.StartNew();
        var plans = new List<QueryPlan>();
        var partial = new List<string>();
        _ = _remote.FollowAsync(SourceStatuses, () => IsRunning);
        try
        {
            await foreach (var evt in _orchestrator.ExecuteAsync(sources, query, cancellationToken))
            {
                switch (evt)
                {
                    case SourceStarted started:
                        plans.Add(started.Plan);
                        SourceStatuses.Add(new SourceRunStatus
                        {
                            SourceId = started.SourceId,
                            SourceName = started.SourceName,
                            Mode = DescribeMode(started.Plan),
                            PlanDetails = DescribePlan(started.Plan),
                            State = "Running",
                        });
                        ExecutionModeText = DescribeOverallMode(plans);
                        break;

                    case EntriesReceived received:
                        foreach (var entry in received.Entries)
                        {
                            Entries.Add(entry);
                        }

                        ResultCount = Entries.Count;
                        if (Status(received.SourceId) is { } running)
                        {
                            running.Records += received.Entries.Count;
                        }

                        DurationText = Format(stopwatch.Elapsed);
                        if (sinceYield.Elapsed >= UiDispatcher.Slice)
                        {
                            await UiDispatcher.YieldAsync();
                            sinceYield.Restart();
                        }

                        break;

                    case SourceCompleted completed when Status(completed.SourceId) is { } row:
                        var summary = completed.ScannedCount != completed.RecordCount
                            ? $"matched of {completed.ScannedCount:N0} scanned · {Format(completed.Duration)}"
                            : $"in {Format(completed.Duration)}";
                        partial.AddRange(completed.PartialReasons);
                        row.Finish(completed.PartialReasons.Count > 0 ? "Read in part" : "Done", completed.PartialReasons.Count > 0 ? StatusKind.Warning : StatusKind.Success,
                            string.Join(Environment.NewLine, [summary, .. completed.PartialReasons]));
                        break;

                    case SourceFailed failed:
                        var failedRow = Status(failed.SourceId);
                        if (failedRow is not null)
                        {
                            failedRow.Finish($"Failed ({failed.Category})", StatusKind.Error, $"{failed.Message} {failed.SuggestedAction}" +
                                (failed.RecordsReceived > 0 ? $" {failed.RecordsReceived:N0} records were received before the failure." : string.Empty));
                        }

                        ShowBanner($"Source '{failed.SourceName}' failed: {failed.Message}", StatusKind.Error);
                        break;

                    case SourceCancelled cancelled when Status(cancelled.SourceId) is { } cancelledRow:
                        cancelledRow.Finish("Cancelled", StatusKind.Warning, "received before cancellation");
                        break;

                    case QueryCompleted done:
                        Complete(done, partial);
                        break;
                }
            }

            await OrderByTimeAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Search failed");
            SetStatus($"Search failed: {SensitiveDataDetector.Mask(ex.Message)}", StatusKind.Error);
        }
        finally
        {
            IsRunning = false;
        }
    }

    /// <summary>Several files and servers arrive one after the other; the reader expects one timeline.</summary>
    private async Task OrderByTimeAsync(CancellationToken cancellationToken)
    {
        var version = _results.Version;
        var snapshot = Entries.ToArray();
        var ordered = await Task.Run(() => TimeOrder.Merge(snapshot), CancellationToken.None);
        if (ordered is null || cancellationToken.IsCancellationRequested || version != _results.Version)
        {
            return;
        }

        var selected = SelectedEntry;
        _results.Entries.ReplaceWith(ordered);
        SelectedEntry = selected;
    }

    private void Complete(QueryCompleted done, IReadOnlyList<string> partial)
    {
        DurationText = Format(done.Duration);
        if (done.Cancelled)
        {
            _results.Accuracy = ResultAccuracy.Partial;
            _results.AccuracyReason = "The search was cancelled.";
            SetStatus($"Cancelled. {done.TotalRecords:N0} records were received.", StatusKind.Warning);
        }
        else if (done.LimitReached)
        {
            _results.Accuracy = ResultAccuracy.Partial;
            _results.AccuracyReason = $"The result limit of {_settings.Current.MaxResults:N0} records was reached.";
            SetStatus($"{done.TotalRecords:N0} records — limit reached, results are incomplete.", StatusKind.Warning);
            ShowBanner($"Only the first {done.TotalRecords:N0} matching records are shown. Narrow the search or raise the limit in Settings.", StatusKind.Warning);
        }
        else if (done.FailedSources > 0)
        {
            _results.Accuracy = ResultAccuracy.Partial;
            _results.AccuracyReason = $"{CountedConverter.Of(done.FailedSources, "source")} failed.";
            SetStatus($"{done.TotalRecords:N0} records — {CountedConverter.Of(done.FailedSources, "source")} failed, results are incomplete.", StatusKind.Warning);
        }
        else if (done.RegexTimeouts > 0)
        {
            _results.Accuracy = ResultAccuracy.Partial;
            _results.AccuracyReason = $"The regular expression took too long on {done.RegexTimeouts:N0} texts, which were treated as not matching.";
            SetStatus($"{done.TotalRecords:N0} records, but results are incomplete. {_results.AccuracyReason}", StatusKind.Warning);
        }
        else if (done.PartialSources > 0)
        {
            // Often wanted, because reading only the end of remote files is the usual setting. It still has to be said.
            _results.Accuracy = ResultAccuracy.Partial;
            _results.AccuracyReason = $"{CountedConverter.Of(done.PartialSources, "source")} read in part. {string.Join(" ", partial.Take(3))}" +
                                      (partial.Count > 3 ? $" There are {partial.Count - 3:N0} more notes." : string.Empty);
            SetStatus($"{CountedConverter.Of(done.TotalRecords, "record")} from a part of the logs. {CountedConverter.Of(done.PartialSources, "source")} read in part.", StatusKind.Warning);
            ShowBanner(_results.AccuracyReason, StatusKind.Warning);
        }
        else
        {
            _results.Accuracy = ResultAccuracy.ExactLocal;
            SetStatus($"{CountedConverter.Of(done.TotalRecords, "record")}.", StatusKind.Success);
        }
    }

    // ---- Live tail ---------------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task StartTailAsync()
    {
        if (IsRunning)
        {
            SearchCancelCommand.Execute(null);
        }

        var tailable = _session.SelectedSources
            .Select(s => (Source: s, Connector: _connectors.TryGet(s.ProviderId, out var c) ? c as ILiveTailConnector : null))
            .Where(t => t.Connector is not null)
            .ToList();
        if (tailable.Count == 0)
        {
            SetStatus("None of the selected sources supports live tail.", StatusKind.Warning);
            return;
        }

        LocalQueryFilter filter;
        try
        {
            // Time ranges do not apply to a live view; every other condition filters incoming records (FR-014).
            filter = LocalQueryFilter.Compile(BuildQuery(BuildDefinition() with { RelativeRange = "all" }));
        }
        catch (Exception ex) when (ex is QueryValidationException or FormatException)
        {
            SetStatus(ex.Message, StatusKind.Error);
            return;
        }

        _results.Reset();
        _results.IsLiveTail = true;
        _results.Accuracy = ResultAccuracy.Partial;
        _results.AccuracyReason = LiveReason;
        SourceStatuses.Clear();
        ContinuityMarks.Clear();
        ResultCount = 0;
        IsTailing = true;
        IsTailPaused = false;
        ExecutionModeText = "Live tail (local)";
        ShowBanner("Live tail: showing records as they are written. This is a live view, not a complete historical record.", StatusKind.Neutral);
        SetStatus($"Following {tailable.Count} source(s)…", StatusKind.Running);

        _tailCts = new CancellationTokenSource();
        _tailGate = new PauseGate();
        var token = _tailCts.Token;
        var gate = _tailGate;
        var channel = Channel.CreateBounded<(string SourceId, TailEvent Event)>(new BoundedChannelOptions(2048)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
        });

        foreach (var (source, connector) in tailable)
        {
            SourceStatuses.Add(new SourceRunStatus { SourceId = source.Id, SourceName = source.Name, Mode = "Live tail", State = "Following" });
            _ = Task.Run(async () =>
            {
                try
                {
                    await foreach (var evt in connector!.TailAsync(source.Id, source.Configuration, new TailOptions { InitialLines = 200 }, token))
                    {
                        await channel.Writer.WriteAsync((source.Id, evt), token);
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    await channel.Writer.WriteAsync((source.Id, new TailNotice(source.Id, SensitiveDataDetector.Mask(ex.Message), TailNoticeKind.Stopped)), CancellationToken.None);
                }
            }, token);
        }

        _ = _remote.FollowAsync(SourceStatuses, () => IsTailing);
        var cap = Math.Max(1_000, _settings.Current.MaxResults);
        try
        {
            while (!token.IsCancellationRequested)
            {
                // While paused the reader stops pulling; the bounded channel then stops the file readers (no data loss).
                await gate.WaitAsync(token);
                var first = await channel.Reader.ReadAsync(token);

                // The view can have been paused while this was waiting for a record.
                await gate.WaitAsync(token);
                var added = HandleTailEvent(first.SourceId, first.Event, filter);
                while (added < 500 && !gate.IsPaused && channel.Reader.TryRead(out var next))
                {
                    added += HandleTailEvent(next.SourceId, next.Event, filter);
                }

                if (Entries.Count > cap)
                {
                    // Bound memory: the oldest records leave the live view in chunks.
                    var remove = Entries.Count - cap + 1_000;
                    for (var i = 0; i < remove && Entries.Count > 0; i++)
                    {
                        Entries.RemoveAt(0);
                    }
                }

                ResultCount = Entries.Count;
                if (_liveBatch.Count > 0)
                {
                    var batch = _liveBatch.ToArray();
                    _liveBatch.Clear();
                    await _live.PublishAsync(batch, token);
                }

                await UiDispatcher.YieldAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _liveBatch.Clear();
            _live.Complete();
            IsTailing = false;
            IsTailPaused = false;
            SetStatus($"Tail stopped. {Entries.Count:N0} records in view.", StatusKind.Neutral);
        }
    }

    private int HandleTailEvent(string sourceId, TailEvent evt, LocalQueryFilter filter)
    {
        switch (evt)
        {
            case TailRecord record when filter.Matches(record.Entry):
                Entries.Add(_masker.Apply(record.Entry));
                if (_live.IsWanted)
                {
                    _liveBatch.Add(record.Entry);
                }

                if (Status(sourceId) is { } row)
                {
                    row.Records++;
                }

                return 1;
            case TailNotice notice when Status(sourceId) is { } noticeRow:
                noticeRow.Message = notice.Message;
                noticeRow.Kind = notice.Kind is TailNoticeKind.Info or TailNoticeKind.Rotated or TailNoticeKind.Reconnected ? StatusKind.Running : StatusKind.Warning;
                if (notice.Kind is TailNoticeKind.Gap or TailNoticeKind.Truncated or TailNoticeKind.PossibleDuplicate or TailNoticeKind.Uncertain or TailNoticeKind.Stopped)
                {
                    AddContinuityMark(new ContinuityMark(DateTimeOffset.Now, noticeRow.SourceName, notice.Message));
                }

                return 0;
            default:
                return 0;
        }
    }

    private const string LiveReason = "Live tail shows new records only.";
    private const int MaxContinuityMarks = 100;

    private void AddContinuityMark(ContinuityMark mark)
    {
        ContinuityMarks.Insert(0, mark);
        if (ContinuityMarks.Count > MaxContinuityMarks)
        {
            ContinuityMarks.RemoveAt(MaxContinuityMarks);
        }

        // Every analysis of these records shows this reason, so a gap is not forgotten on another page.
        _results.AccuracyReason = $"{LiveReason} There are {ContinuityMarks.Count:N0} place(s) where records may be missing or repeated.";
    }

    [RelayCommand]
    private void PauseTail()
    {
        _remote.SetPaused(SourceStatuses, true);
        _tailGate?.Pause();
        IsTailPaused = true;
        SetStatus("Tail paused. New records are held back until you resume.", StatusKind.Warning);
    }

    [RelayCommand]
    private void ResumeTail()
    {
        _remote.SetPaused(SourceStatuses, false);
        _tailGate?.Resume();
        IsTailPaused = false;
        SetStatus("Following…", StatusKind.Running);
    }

    [RelayCommand]
    private void StopTail()
    {
        _tailGate?.Resume();
        _tailCts?.Cancel();
        _tailCts = null;
    }

    [RelayCommand]
    private void ClearView()
    {
        Entries.Clear();
        ResultCount = 0;
        SelectedEntry = null;
    }

    // ---- Saved queries and history -----------------------------------------------------------------------------

    [RelayCommand]
    private async Task SaveQueryAsync()
    {
        var definition = BuildDefinition();
        var name = _dialogs.Prompt("Save query", "Name for this query:", definition.ToString());
        if (name is null)
        {
            return;
        }

        var category = _dialogs.Prompt("Save query", "Category (optional, e.g. Payments):", "General");
        await _session.SaveQueryAsync(new SavedQuery
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Category = string.IsNullOrWhiteSpace(category) ? null : category,
            Definition = definition,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        SetStatus($"Query '{name}' saved.", StatusKind.Success);
    }

    public async Task ApplyDefinitionAsync(QueryDefinition definition, bool run = true)
    {
        SearchText = definition.SearchText;
        UseRegex = definition.UseRegex;
        CaseSensitive = definition.CaseSensitive;
        CorrelationValue = definition.CorrelationValue;
        SelectedTimeRange = definition.RelativeRange ?? "all";
        CustomFrom = definition.From?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        CustomTo = definition.To?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

        var all = definition.Severities.Count == 0;
        bool Has(LogSeverity s) => all || definition.Severities.Contains(s.ToString(), StringComparer.OrdinalIgnoreCase);
        ShowTrace = Has(LogSeverity.Trace);
        ShowDebug = Has(LogSeverity.Debug);
        ShowInformation = Has(LogSeverity.Information);
        ShowWarning = Has(LogSeverity.Warning);
        ShowError = Has(LogSeverity.Error);
        ShowCritical = Has(LogSeverity.Critical);
        ShowUnknown = Has(LogSeverity.Unknown);

        if (definition.SourceIds.Count > 0)
        {
            foreach (var item in _session.Sources)
            {
                item.IsSelected = definition.SourceIds.Contains(item.Id);
            }
        }

        if (run)
        {
            await SearchCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand]
    private void ErrorsOnly()
    {
        ShowTrace = ShowDebug = ShowInformation = ShowWarning = ShowUnknown = false;
        ShowError = ShowCritical = true;
    }

    /// <summary>A filter hides records. The period does not count, because a live tail has none.</summary>
    public bool HasRecordFilter => !string.IsNullOrEmpty(SearchText) || !string.IsNullOrWhiteSpace(CorrelationValue) || OnlyMalformed ||
                                   !(ShowTrace && ShowDebug && ShowInformation && ShowWarning && ShowError && ShowCritical && ShowUnknown);

    [RelayCommand]
    private void ResetFilters()
    {
        SearchText = null;
        CorrelationValue = null;
        UseRegex = CaseSensitive = OnlyMalformed = false;
        ShowTrace = ShowDebug = ShowInformation = ShowWarning = ShowError = ShowCritical = ShowUnknown = true;
        SelectedTimeRange = "all";
    }

    // ---- Record actions ----------------------------------------------------------------------------------------

    [RelayCommand]
    private void CopyMessage() => UiDispatcher.Copy(SelectedEntry?.Body);

    [RelayCommand]
    private void CopyRaw() => UiDispatcher.Copy(SelectedEntry?.RawRecord ?? SelectedEntry?.Body);

    [RelayCommand]
    private async Task CopyJsonAsync()
    {
        if (SelectedEntry is null)
        {
            return;
        }

        using var stream = new MemoryStream();
        await _exporter.ExportAsync([SelectedEntry], stream, ExportFormat.JsonLines, CancellationToken.None);
        UiDispatcher.Copy(System.Text.Encoding.UTF8.GetString(stream.ToArray()).Trim());
    }

    [RelayCommand]
    private async Task FilterByIdentifierAsync()
    {
        var id = SelectedEntry?.CorrelationId ?? SelectedEntry?.TraceId;
        if (id is null)
        {
            SetStatus("The selected record has no correlation or trace identifier.", StatusKind.Warning);
            return;
        }

        CorrelationValue = id;
        await SearchCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task FindRelatedAsync()
    {
        if (SelectedEntry is not { } entry)
        {
            return;
        }

        var correlation = _navigation.NavigateTo<CorrelationViewModel>();
        await correlation.ShowRelatedAsync(entry, Entries.ToArray());
    }

    [RelayCommand]
    private async Task BookmarkRecordAsync()
    {
        if (SelectedEntry is not { } entry)
        {
            return;
        }

        var title = entry.Body.Length > 80 ? entry.Body[..80] + "…" : entry.Body;
        await _session.AddBookmarkAsync(new Bookmark
        {
            Id = Guid.NewGuid().ToString("N"),
            Kind = BookmarkKind.Record,
            Target = entry.RecordId,
            SourceId = entry.SourceId,
            Title = title,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        SetStatus("Record bookmarked.", StatusKind.Success);
    }

    public void SelectRecord(string sourceId, string recordId)
    {
        var match = Entries.FirstOrDefault(e => e.SourceId == sourceId && e.RecordId == recordId);
        if (match is null)
        {
            SetStatus("The bookmarked record is not in the current results. Run a search that includes it.", StatusKind.Warning);
            return;
        }

        SelectedEntry = match;
    }

    /// <summary>Shows records that another page put into the shared results.</summary>
    public void ShowLoaded(string description)
    {
        StopTail();
        SourceStatuses.Clear();
        BannerText = null;
        ResultCount = Entries.Count;
        DurationText = string.Empty;
        ExecutionModeText = "Loaded from another page";
        SelectedEntry = null;
        SetStatus(description, _results.Accuracy == ResultAccuracy.ExactLocal ? StatusKind.Success : StatusKind.Warning);
        if (_results.AccuracyReason is { } reason)
        {
            ShowBanner(reason, StatusKind.Warning);
        }
    }

    // ---- Log quality -------------------------------------------------------------------------------------------

    /// <summary>Checks how useful the selected records are, or all shown records without a parameter.</summary>
    [RelayCommand]
    private Task AnalyzeQualityAsync(IList? selected)
    {
        var records = selected is null ? Entries.ToArray() : selected.OfType<LogEntry>().ToArray();
        if (records.Length == 0)
        {
            SetStatus("There are no records to check.", StatusKind.Warning);
            return Task.CompletedTask;
        }

        // A selection is complete by definition; all records of an unfinished search are not.
        var limitation = selected is not null || _results.Accuracy == ResultAccuracy.ExactLocal ? null : _results.AccuracyReason ?? "The loaded records are not complete.";
        return _navigation.NavigateTo<LogQualityViewModel>().AnalyzeAsync(records, selected is not null ? "Selected records" : "Records of the Log Explorer", limitation);
    }

    // ---- Export ------------------------------------------------------------------------------------------------

    [RelayCommand]
    private Task ExportAllAsync() => ExportAsync(Entries.ToArray(), "all results");

    [RelayCommand]
    private Task ExportSelectedAsync(IList? selected) =>
        ExportAsync(selected?.OfType<LogEntry>().ToArray() ?? [], "selected records");

    public async Task ExportAsync(IReadOnlyList<LogEntry> records, string description)
    {
        if (records.Count == 0)
        {
            SetStatus("There is nothing to export.", StatusKind.Warning);
            return;
        }

        if (_settings.Current.WarnBeforeSensitiveExport)
        {
            var findings = await Task.Run(() => SensitiveValueScanner.Default.CountRecords(records));
            if (findings.Count > 0)
            {
                var list = string.Join(Environment.NewLine, findings.Select(f => $"  • {f.Key}: {f.Value:N0} record(s)"));
                if (!_dialogs.Confirm("Possible sensitive data",
                        $"The records to export may contain sensitive information:{Environment.NewLine}{list}{Environment.NewLine}{Environment.NewLine}" +
                        "Detection is heuristic. Export anyway?"))
                {
                    return;
                }
            }
        }

        var path = _dialogs.SaveFile("Export " + description,
            "CSV (*.csv)|*.csv|JSON (*.json)|*.json|JSON Lines (*.jsonl)|*.jsonl|Text (*.txt)|*.txt",
            $"logdetective-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        if (path is null)
        {
            return;
        }

        SetStatus($"Exporting {records.Count:N0} records…", StatusKind.Running);
        try
        {
            var format = LogExportService.FormatFromPath(path);
            var count = await Task.Run(async () =>
            {
                await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                return await _exporter.ExportAsync(records, stream, format, CancellationToken.None);
            });
            SetStatus($"Exported {count:N0} records to {path}.", StatusKind.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Export failed: {ex.Message}", StatusKind.Error);
        }
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    public QueryDefinition BuildDefinition()
    {
        var severities = new List<string>();
        var all = ShowTrace && ShowDebug && ShowInformation && ShowWarning && ShowError && ShowCritical && ShowUnknown;
        if (!all)
        {
            if (ShowTrace) severities.Add(nameof(LogSeverity.Trace));
            if (ShowDebug) severities.Add(nameof(LogSeverity.Debug));
            if (ShowInformation) severities.Add(nameof(LogSeverity.Information));
            if (ShowWarning) severities.Add(nameof(LogSeverity.Warning));
            if (ShowError) severities.Add(nameof(LogSeverity.Error));
            if (ShowCritical) severities.Add(nameof(LogSeverity.Critical));
            if (ShowUnknown) severities.Add(nameof(LogSeverity.Unknown));
        }

        return new QueryDefinition
        {
            SearchText = string.IsNullOrEmpty(SearchText) ? null : SearchText,
            UseRegex = UseRegex,
            CaseSensitive = CaseSensitive,
            CorrelationValue = string.IsNullOrWhiteSpace(CorrelationValue) ? null : CorrelationValue.Trim(),
            Severities = severities,
            RelativeRange = SelectedTimeRange == "all" ? null : SelectedTimeRange,
            From = SelectedTimeRange == "custom" ? ParseLocal(CustomFrom, "From") : null,
            To = SelectedTimeRange == "custom" ? ParseLocal(CustomTo, "To") : null,
            SourceIds = _session.SelectedSources.Select(s => s.Id).ToList(),
        };
    }

    private LogQuery BuildQuery(QueryDefinition definition)
    {
        var settings = _settings.Current;
        var query = QueryDefinitionMapper.ToQuery(
            definition,
            DateTimeOffset.UtcNow,
            settings.MaxResults,
            settings.QueryTimeoutSeconds > 0 ? TimeSpan.FromSeconds(settings.QueryTimeoutSeconds) : null);
        return query with { OnlyMalformed = OnlyMalformed, PageSize = settings.PageSize };
    }

    private static DateTimeOffset? ParseLocal(string? text, string name)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (DateTime.TryParse(text, System.Globalization.CultureInfo.CurrentCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var local))
        {
            return new DateTimeOffset(local);
        }

        throw new FormatException($"'{text}' is not a valid {name} date/time. Use e.g. 2026-12-04 10:00.");
    }

    private async Task RecordHistoryAsync(QueryDefinition definition)
    {
        try
        {
            await _session.RecordQueryAsync(definition);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Query history could not be saved");
        }
    }

    private SourceRunStatus? Status(string sourceId) => SourceStatuses.FirstOrDefault(s => s.SourceId == sourceId);

    private void SetStatus(string text, StatusKind kind)
    {
        StatusText = text;
        StatusKind = kind;
    }

    private void ShowBanner(string text, StatusKind kind)
    {
        BannerText = text;
        BannerKind = kind;
    }

    [RelayCommand]
    private void DismissBanner() => BannerText = null;

    internal static string DescribeMode(QueryPlan plan) => plan.Support switch
    {
        QuerySupport.Unsupported => "Unsupported",
        QuerySupport.PartiallySupported => "Hybrid · client-side post-filtering",
        _ => plan.Mode switch
        {
            QueryExecutionMode.Remote => "Remote execution",
            QueryExecutionMode.Hybrid => "Hybrid execution",
            _ => "Local execution",
        },
    };

    private static string DescribeOverallMode(IReadOnlyList<QueryPlan> plans)
    {
        if (plans.Any(p => p.Support == QuerySupport.PartiallySupported))
        {
            return "Partially supported query · some conditions run locally";
        }

        var modes = plans.Select(p => p.Mode).Distinct().ToList();
        return modes.Count switch
        {
            0 => string.Empty,
            1 => modes[0] switch
            {
                QueryExecutionMode.Remote => "Remote execution",
                QueryExecutionMode.Hybrid => "Hybrid execution",
                _ => "Local execution",
            },
            _ => "Hybrid execution (local and remote sources)",
        };
    }

    internal static string DescribePlan(QueryPlan plan)
    {
        var lines = new List<string>();
        if (plan.RemoteConditions.Count > 0)
        {
            lines.Add("At the source: " + string.Join("; ", plan.RemoteConditions));
        }

        if (plan.LocalConditions.Count > 0)
        {
            lines.Add("On this machine: " + string.Join("; ", plan.LocalConditions));
        }

        lines.AddRange(plan.UnsupportedReasons.Select(r => "Unsupported: " + r));
        lines.AddRange(plan.Notes);
        return lines.Count == 0 ? "No conditions: every record is returned." : string.Join(Environment.NewLine, lines);
    }

    private static string Format(TimeSpan elapsed) =>
        elapsed.TotalSeconds < 1 ? $"{elapsed.TotalMilliseconds:N0} ms" : $"{elapsed.TotalSeconds:N1} s";
}
