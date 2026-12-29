using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Fields;
using LogDetective.Application.Relationships;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Analysis;
using LogDetective.Domain.Logs;
using Microsoft.Extensions.Logging;

namespace LogDetective.Desktop.ViewModels.Investigation;

/// <summary>A transaction in the list.</summary>
public sealed record TransactionRow(Transaction Transaction)
{
    public string Id => Transaction.Id;

    public DateTimeOffset? Start => Transaction.Start;

    public string Services => string.Join(", ", Transaction.Services);

    public int Records => Transaction.Confirmed.Count;

    public int Errors => Transaction.ErrorCount;

    public TimeSpan? Duration => Transaction.ObservedDuration;

    public string Issues => string.Join(" ", Transaction.Issues.Select(i => i.Message));

    public StatusKind Kind => Transaction.HasErrors ? StatusKind.Error : Transaction.Issues.Count > 0 ? StatusKind.Warning : StatusKind.Neutral;
}

/// <summary>
/// Visual investigation of the records in the Log Explorer. All views share one selected transaction, one selected record
/// and one replay position.
/// </summary>
public sealed partial class InvestigationViewModel : ObservableObject, INavigationAware, IRunnablePage
{
    private readonly RelationshipEngine _engine;
    private readonly ResultsStore _results;
    private readonly WorkspaceSession _session;
    private readonly NavigationService _navigation;
    private readonly ILogger<InvestigationViewModel> _logger;
    private readonly Debounce _filtering = new(TimeSpan.FromMilliseconds(200));
    private List<TransactionRow> _all = [];
    private Dictionary<string, int> _series = [];
    private (int Version, int Count, object? Rules, object? Settings) _analyzed;

    public InvestigationViewModel(
        RelationshipEngine engine, ResultsStore results, WorkspaceSession session, NavigationService navigation, ServiceMapViewModel map, TimelineViewModel timeline,
        ILogger<InvestigationViewModel> logger)
    {
        _engine = engine;
        _results = results;
        _session = session;
        _navigation = navigation;
        _logger = logger;
        Map = map;
        Timeline = timeline;
        Trace.EntrySelected += (_, entry) => SelectedEntry = entry;
        Map.TransactionRequested += (_, id) => SelectedTransaction = _all.FirstOrDefault(t => t.Id == id);
        Timeline.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TimelineViewModel.SelectedEntry) && Timeline.SelectedEntry is { } entry)
            {
                SelectRecord(entry);
            }
        };
        Replay.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ReplayViewModel.SelectedEntry) && Replay.SelectedEntry is { } entry)
            {
                SelectRecord(entry);
            }
        };
        Replay.Moved += (_, activity) =>
        {
            CursorTime = activity is null ? null : Replay.Position;
            Map.ShowActivity(activity);
        };
    }

    public TraceViewModel Trace { get; } = new();

    public ServiceMapViewModel Map { get; }

    public TimelineViewModel Timeline { get; }

    public ReplayViewModel Replay { get; } = new();

    public BatchObservableCollection<TransactionRow> Transactions { get; } = [];

    [ObservableProperty] private TransactionRow? selectedTransaction;
    [ObservableProperty] private string filter = string.Empty;
    [ObservableProperty] private bool onlyProblems;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail))]
    private LogEntry? selectedEntry;

    /// <summary>Replay position shown in every view, or null when the replay is off.</summary>
    [ObservableProperty] private DateTimeOffset? cursorTime;

    [ObservableProperty] private bool isRunning;
    [ObservableProperty] private bool isEmpty = true;
    [ObservableProperty] private string status = string.Empty;
    [ObservableProperty] private StatusKind statusKind = StatusKind.Neutral;
    [ObservableProperty] private IReadOnlyList<string> notes = [];

    public LogDetailViewModel? Detail => SelectedEntry is { } entry ? new LogDetailViewModel(entry, SourceNameConverter.NameOf(entry.SourceId), _session.Clock) : null;

    public void OnNavigatedTo()
    {
        // A live tail changes all the time; there the user decides when to look again.
        if (!IsRunning)
        {
            _ = EnsureAnalyzedAsync();
        }
    }

    /// <summary>Waits for a running analysis and analyzes again when the records or rules have changed since.</summary>
    public async Task EnsureAnalyzedAsync()
    {
        await (AnalyzeCommand.ExecutionTask ?? Task.CompletedTask);
        if (_analyzed != Current())
        {
            await AnalyzeCommand.ExecuteAsync(null);
        }
    }

    private (int, int, object?, object?) Current() => (_results.Version, _results.Entries.Count, _session.Current?.CorrelationRules, _session.Current?.Relationships);

    ICommand IRunnablePage.RunPage => AnalyzeCommand;

    ICommand IRunnablePage.CancelPage => AnalyzeCancelCommand;

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task AnalyzeAsync(CancellationToken cancellationToken)
    {
        var workspace = _session.Workspace;
        var state = Current();
        var entries = _results.Entries.ToArray();
        IsEmpty = entries.Length == 0;
        IsRunning = true;
        SetStatus($"Relating {entries.Length:N0} records…", StatusKind.Running);
        try
        {
            var names = workspace.Sources.ToDictionary(s => s.Id, s => s.Name);
            var clock = _session.Clock;
            var (result, rows, series) = await Task.Run(() =>
            {
                var analysis = _engine.Analyze(entries, workspace.CorrelationRules, workspace.Relationships, names, cancellationToken);
                return (analysis, analysis.Transactions.Select(t => new TransactionRow(t)).ToList(),
                    entries.Select(e => e.ServiceName ?? e.SourceId).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
                        .Select((s, i) => (s, i)).ToDictionary(p => p.s, p => p.i, StringComparer.OrdinalIgnoreCase));
            }, cancellationToken);
            _all = rows;
            _series = series;
            SelectedEntry = null;
            ApplyFilter();
            SelectedTransaction = Transactions.FirstOrDefault(t => t.Errors > 0) ?? Transactions.FirstOrDefault();
            SetStatus("Preparing the map, the timeline and the replay…", StatusKind.Running);
            await Task.WhenAll(Map.ShowAsync(result.Transactions, cancellationToken), Timeline.ShowAsync(entries, clock), Replay.ShowAsync(entries, clock));
            Notes =
            [
                .. _results.Accuracy is ResultAccuracy.Partial ? [_results.AccuracyReason ?? "The loaded records are incomplete, so transactions can be incomplete too."] : Array.Empty<string>(),
                .. clock.IsCorrecting ? ["Clock corrections are in use. Every view on this page shows corrected times; the records keep their original timestamps. Change this under Clock Analysis."] : Array.Empty<string>(),
                .. result.Notes,
                .. result.Clocks.Select(c => $"{c.Count:N0} records of {c.EffectOrigin} are older than their cause in {c.CauseOrigin}, by up to {DurationText.Humanize(c.LargestDifference)}. The clocks probably differ. Clock Analysis shows by how much and can suggest a correction."),
            ];
            _analyzed = state;
            SetStatus($"{CountedConverter.Of(_all.Count, "transaction")} from {CountedConverter.Of(entries.Length, "record")}. {result.Unrelated:N0} records have no identifier and belong to none.", StatusKind.Success);
        }
        catch (OperationCanceledException)
        {
            SetStatus("The analysis was cancelled.", StatusKind.Warning);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Relationship analysis failed");
            SetStatus("The analysis failed. Details are in the diagnostic log.", StatusKind.Error);
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand]
    private void OpenTransactionInExplorer()
    {
        if (SelectedTransaction is not { } row)
        {
            return;
        }

        _results.Load(row.Transaction.Confirmed.Select(m => m.Entry).ToList(), _results.Accuracy, _results.AccuracyReason);
        _navigation.NavigateTo<LogExplorerViewModel>().ShowLoaded($"{row.Records:N0} records of {row.Id}.");
    }

    [RelayCommand]
    private void ShowRecordInExplorer()
    {
        if (SelectedEntry is { } entry)
        {
            _navigation.NavigateTo<LogExplorerViewModel>().SelectRecord(entry.SourceId, entry.RecordId);
        }
    }

    [RelayCommand] private void GoExplorer() => _navigation.NavigateTo<LogExplorerViewModel>();

    /// <summary>Selects a record and the transaction it belongs to.</summary>
    public void SelectRecord(LogEntry entry)
    {
        if (SelectedTransaction?.Transaction.Confirmed.Any(m => ReferenceEquals(m.Entry, entry)) != true &&
            _all.FirstOrDefault(t => t.Transaction.Confirmed.Any(m => ReferenceEquals(m.Entry, entry))) is { } owner)
        {
            SelectedTransaction = owner;
        }

        SelectedEntry = entry;
    }

    partial void OnSelectedTransactionChanged(TransactionRow? value)
    {
        SelectedEntry = null;
        Trace.Show(value?.Transaction, service => _series.GetValueOrDefault(service, int.MaxValue));
    }

    partial void OnSelectedEntryChanged(LogEntry? value)
    {
        Trace.Follow(value);
        Map.SelectService(value is null ? null : value.ServiceName ?? value.SourceId);
        if (value is not null)
        {
            Replay.SeekTo(value);
        }
    }

    partial void OnFilterChanged(string value) => _filtering.Run(ApplyFilter);

    partial void OnOnlyProblemsChanged(bool value) => ApplyFilter();

    private void ApplyFilter()
    {
        var selected = SelectedTransaction;
        Transactions.ReplaceWith(_all.Where(t => (!OnlyProblems || t.Kind != StatusKind.Neutral) &&
            (Filter.Length == 0 || t.Id.Contains(Filter, StringComparison.OrdinalIgnoreCase) || t.Services.Contains(Filter, StringComparison.OrdinalIgnoreCase) ||
             t.Transaction.Identifiers.Any(i => i.Contains(Filter, StringComparison.OrdinalIgnoreCase)))));
        SelectedTransaction = selected is not null && Transactions.Contains(selected) ? selected : null;
    }

    private void SetStatus(string message, StatusKind kind)
    {
        Status = message;
        StatusKind = kind;
    }
}
