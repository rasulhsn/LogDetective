using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Clocks;
using LogDetective.Application.Fields;
using LogDetective.Application.Relationships;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Analysis;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.Logging;

namespace LogDetective.Desktop.ViewModels.Investigation;

/// <summary>A clock in the comparison table.</summary>
public sealed partial class ClockRow(ClockResult result, TimeSpan? correction) : ObservableObject
{
    public ClockResult Result => result;

    public string Offset => result.IsReference ? "Reference" : result.Estimate is { } e ? DurationText.HumanizeSigned(e) : result.IsOffsetCertain ? result.Range : "Unknown";

    public string Range => result.IsReference ? "—" : result.Range;

    public string Evidence => result.IsReference ? "—" : result.Evidence.ToString();

    public string Samples => result.IsReference ? "—" : result.Samples.ToString("N0");

    public string Rejected => result.IsReference ? "—" : result.Rejected.ToString("N0");

    public StatusKind Kind => result.IsOffsetCertain ? StatusKind.Warning : result.IsReference || result.Evidence >= ClockEvidence.Moderate ? StatusKind.Success : StatusKind.Neutral;

    public string Zone => result.Facts.Zone switch { ZoneUse.Stated => "stated", ZoneUse.Missing => "missing", ZoneUse.Mixed => "partly missing", _ => "not known" };

    public string Precision => result.Facts.Precision is { } p ? DurationText.Humanize(p) : "—";

    public string Correction => correction is { } c ? DurationText.HumanizeSigned(c) : "—";

    public bool HasCorrection => correction is not null;

    public string Suggestion => result.SuggestedCorrection is { } s ? DurationText.HumanizeSigned(s) : string.Empty;

    public bool HasSuggestion => result.SuggestedCorrection is not null && result.SuggestedCorrection != correction;

    /// <summary>Text the user edits, such as <c>-2.4s</c>.</summary>
    [ObservableProperty] private string manual = (correction ?? result.SuggestedCorrection) is { } value ? DurationText.Format(value) : string.Empty;

    [ObservableProperty] private string? error;
}

public sealed record ClockFindingRow(ClockFinding Finding)
{
    public StatusKind Kind => !Finding.IsClockIssue ? StatusKind.Neutral : Finding.Evidence >= ClockEvidence.Moderate ? StatusKind.Warning : StatusKind.Neutral;

    public string Offset => Finding.Estimate is { } e ? DurationText.HumanizeSigned(e) : Finding.Range;

    public string KindName => Finding.Kind switch
    {
        ClockIssueKind.Offset => "Clock offset", ClockIssueKind.Drift => "Clock drift", ClockIssueKind.SuddenChange => "Sudden change", ClockIssueKind.TimeZone => "Time zone",
        ClockIssueKind.MissingTimeZone => "Zone not stated", ClockIssueKind.Precision => "Precision", ClockIssueKind.UnreadableTimestamps => "Reading of timestamps",
        ClockIssueKind.OutOfOrder => "Order of writing", ClockIssueKind.DelayedIngestion => "Late arrival", ClockIssueKind.NegativeDuration => "Negative duration",
        ClockIssueKind.NotComparable => "Not comparable", _ => "Not enough evidence",
    };
}

public sealed record EvidenceShare(string Name, int Count);

public sealed partial class ClockEventRuleItem(ClockEventPhase phase, string condition) : ObservableObject
{
    public static IReadOnlyList<ClockEventPhase> Phases { get; } = Enum.GetValues<ClockEventPhase>();

    [ObservableProperty] private ClockEventPhase phase = phase;
    [ObservableProperty] private string condition = condition;
    [ObservableProperty] private string? error;
}

/// <summary>Compares the clocks behind the loaded records and manages the corrections of the workspace.</summary>
public sealed partial class ClockAnalysisViewModel : ObservableObject, INavigationAware, IRunnablePage
{
    private const int MaxExamples = 25;
    private const string Automatic = "Choose automatically";

    private readonly ClockAnalyzer _analyzer;
    private readonly ResultsStore _results;
    private readonly WorkspaceSession _session;
    private readonly NavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly Application.Ldql.Execution.RecordExpressions _expressions;
    private readonly ILogger<ClockAnalysisViewModel> _logger;
    private readonly LatestResult _comparing = new();
    private (int, int, object?, object?) _analyzed;
    private bool _loading;

    public ClockAnalysisViewModel(
        ClockAnalyzer analyzer, ResultsStore results, WorkspaceSession session, NavigationService navigation, IDialogService dialogs,
        Application.Ldql.Execution.RecordExpressions expressions, ILogger<ClockAnalysisViewModel> logger)
    {
        _analyzer = analyzer;
        _results = results;
        _session = session;
        _navigation = navigation;
        _dialogs = dialogs;
        _expressions = expressions;
        _logger = logger;
        session.WorkspaceSwitched += (_, _) => LoadSettings();
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkspaceSession.Current))
            {
                OnPropertyChanged(nameof(UseCorrections));
                OnPropertyChanged(nameof(CorrectionState));
                OnPropertyChanged(nameof(IsCorrecting));
                OnPropertyChanged(nameof(HasCorrections));
            }
        };
        LoadSettings();
    }

    public BatchObservableCollection<ClockRow> Clocks { get; } = [];

    public BatchObservableCollection<ClockFindingRow> Findings { get; } = [];

    public ObservableCollection<ClockEventRuleItem> EventRules { get; } = [];

    public IReadOnlyList<ClockGrouping> Groupings { get; } = Enum.GetValues<ClockGrouping>();

    [ObservableProperty] private ClockAnalysis analysis = ClockAnalysis.Empty;
    [ObservableProperty] private IReadOnlyList<ClockResult> chart = [];
    [ObservableProperty] private IReadOnlyList<string> references = [Automatic];
    [ObservableProperty] private string selectedReference = Automatic;
    [ObservableProperty] private ClockGrouping grouping;
    [ObservableProperty] private ClockRow? selected;
    [ObservableProperty] private ClockResult? selectedResult;
    [ObservableProperty] private ClockFindingRow? selectedFinding;
    [ObservableProperty] private IReadOnlyList<Transaction> examples = [];
    [ObservableProperty] private Transaction? selectedExample;
    [ObservableProperty] private ClockComparison comparison = ClockComparison.Empty;
    [ObservableProperty] private string comparisonNote = string.Empty;

    /// <summary>The comparison that shows the offset over time, or null when there are too few samples.</summary>
    [ObservableProperty] private ClockPair? drift;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail))]
    private LogEntry? selectedEntry;

    [ObservableProperty] private bool isRunning;
    [ObservableProperty] private bool isEmpty = true;
    [ObservableProperty] private string status = string.Empty;
    [ObservableProperty] private StatusKind statusKind = StatusKind.Neutral;
    [ObservableProperty] private IReadOnlyList<string> notes = [];
    [ObservableProperty] private string largestOffset = "—";
    [ObservableProperty] private int clocksWithIssues;
    [ObservableProperty] private IReadOnlyList<EvidenceShare> evidence = [];
    [ObservableProperty] private string? settingsMessage;

    public LogDetailViewModel? Detail => SelectedEntry is { } entry ? new LogDetailViewModel(entry, SourceNameConverter.NameOf(entry.SourceId), _session.Clock) : null;

    // ---- Corrections -------------------------------------------------------------------------------------------

    private IReadOnlyList<ClockCorrection> Corrections => _session.Current?.Relationships.ClockCorrections ?? [];

    public bool HasCorrections => Corrections.Count > 0;

    public bool IsCorrecting => _session.Clock.IsCorrecting;

    public string CorrectionState => !HasCorrections ? "All views show original timestamps. No correction is set."
        : IsCorrecting ? $"Views show estimated times: {CountedConverter.Of(Corrections.Count, "correction")} in use. Original timestamps are unchanged."
        : $"Views show original timestamps. {CountedConverter.Of(Corrections.Count, "correction")} switched off.";

    /// <summary>Switches every view between original and estimated times.</summary>
    public bool UseCorrections
    {
        get => _session.Current?.Relationships.UseClockCorrections ?? true;
        set
        {
            if (value != UseCorrections)
            {
                _ = ChangeAsync(r => r with { UseClockCorrections = value });
            }
        }
    }

    [RelayCommand]
    private Task ApproveSuggestionAsync(ClockRow? row) =>
        (row ?? Selected) is { Result.SuggestedCorrection: { } value } clock ? SetCorrectionAsync(clock.Result.Origin, value) : Task.CompletedTask;

    [RelayCommand]
    private async Task ApproveAllAsync()
    {
        var suggested = Clocks.Where(c => c.HasSuggestion).ToList();
        if (suggested.Count > 0 && _dialogs.Confirm("Use suggested corrections",
                "These estimates will move the times of all views. The records keep their original timestamps.\n\n" + string.Join("\n", suggested.Select(c => $"{c.Result.Origin}: {c.Suggestion} ({c.Evidence.ToLowerInvariant()} evidence)"))))
        {
            await ChangeAsync(r => r with
            {
                UseClockCorrections = true,
                ClockCorrections = [.. r.ClockCorrections.Where(c => !suggested.Any(s => Same(s.Result.Origin, c.Origin))), .. suggested.Select(s => new ClockCorrection(s.Result.Origin, s.Result.SuggestedCorrection!.Value))],
            });
        }
    }

    [RelayCommand]
    private async Task ApplyManualAsync(ClockRow? row)
    {
        if ((row ?? Selected) is not { } clock)
        {
            return;
        }

        clock.Error = DurationText.TryParseSigned(clock.Manual, out var value) ? null : "Write a number with a unit, such as -850ms or +2.4s.";
        if (clock.Error is null)
        {
            await SetCorrectionAsync(clock.Result.Origin, value);
        }
    }

    [RelayCommand]
    private Task ResetCorrectionAsync(ClockRow? row) => (row ?? Selected) is { } clock
        ? ChangeAsync(r => r with { ClockCorrections = r.ClockCorrections.Where(c => !Same(c.Origin, clock.Result.Origin)).ToList() })
        : Task.CompletedTask;

    [RelayCommand]
    private Task ResetAllCorrectionsAsync() => HasCorrections && _dialogs.Confirm("Reset all corrections", "Remove every clock correction of this workspace? All views will show original timestamps.")
        ? ChangeAsync(r => r with { ClockCorrections = [] })
        : Task.CompletedTask;

    private Task SetCorrectionAsync(string origin, TimeSpan value) => ChangeAsync(r => r with
    {
        UseClockCorrections = true,
        ClockCorrections = [.. r.ClockCorrections.Where(c => !Same(c.Origin, origin)), .. value == TimeSpan.Zero ? [] : new[] { new ClockCorrection(origin, value) }],
    });

    private async Task ChangeAsync(Func<RelationshipSettings, RelationshipSettings> change)
    {
        await _session.UpdateAsync(w => w with { Relationships = change(w.Relationships) });
        ShowClocks();
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    // ---- Analysis ----------------------------------------------------------------------------------------------

    public void OnNavigatedTo()
    {
        if (!IsRunning)
        {
            _ = EnsureAnalyzedAsync();
        }
    }

    /// <summary>Waits for a running analysis and analyzes again when the records, rules or settings have changed since.</summary>
    public async Task EnsureAnalyzedAsync()
    {
        await (AnalyzeCommand.ExecutionTask ?? Task.CompletedTask);
        if (_analyzed != Current())
        {
            await AnalyzeCommand.ExecuteAsync(null);
        }
        else
        {
            ShowClocks();
        }
    }

    private (int, int, object?, object?) Current() => (_results.Version, _results.Entries.Count, _session.Current?.CorrelationRules, _session.Current?.Clocks);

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
        SetStatus($"Comparing the clocks of {entries.Length:N0} records…", StatusKind.Running);
        try
        {
            var names = SourceNames();
            Analysis = await Task.Run(() => _analyzer.Analyze(entries, workspace.CorrelationRules, workspace.Relationships, workspace.Clocks, names, cancellationToken), cancellationToken);
            _analyzed = state;
            ClocksWithIssues = Analysis.Findings.Where(f => f.IsClockIssue).Select(f => f.Origin).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            LargestOffset = Analysis.Largest is { Estimate: { } largest } ? DurationText.HumanizeSigned(largest) : "none";
            Evidence = Enum.GetValues<ClockEvidence>().Reverse().Select(e => new EvidenceShare(e.ToString(), Analysis.Clocks.Count(c => !c.IsReference && c.Evidence == e))).ToList();
            Findings.ReplaceWith(Analysis.Findings.Select(f => new ClockFindingRow(f)));
            _loading = true;
            References = [Automatic, .. Analysis.Clocks.Select(c => c.Origin).Order(StringComparer.OrdinalIgnoreCase)];
            SelectedReference = References.FirstOrDefault(r => Same(r, workspace.Clocks.Reference ?? string.Empty)) ?? Automatic;
            _loading = false;
            ShowClocks();
            SelectedFinding = Findings.FirstOrDefault();
            Notes =
            [
                .. _results.Accuracy is ResultAccuracy.Partial ? [_results.AccuracyReason ?? "The loaded records are incomplete, so samples are missing."] : Array.Empty<string>(),
                .. Analysis.Notes,
            ];
            SetStatus($"{CountedConverter.Of(Analysis.Clocks.Count, "clock")} from {entries.Length:N0} records, {CountedConverter.Of(Analysis.Pairs.Sum(p => p.Samples), "related pair")}. Results are estimates from relationships between records.", StatusKind.Success);
        }
        catch (OperationCanceledException)
        {
            SetStatus("The analysis was cancelled.", StatusKind.Warning);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Clock analysis failed");
            SetStatus("The analysis failed. Details are in the diagnostic log.", StatusKind.Error);
        }
        finally
        {
            IsRunning = false;
        }
    }

    private Dictionary<string, string> SourceNames() => _session.Workspace.Sources.ToDictionary(s => s.Id, s => s.Name);

    private void ShowClocks()
    {
        var chosen = Selected?.Result.Origin;
        Clocks.ReplaceWith(Analysis.Clocks.Select(c => new ClockRow(c, Corrections.LastOrDefault(x => Same(x.Origin, c.Origin))?.Correction)));
        Chart = Analysis.Clocks;
        Selected = Clocks.FirstOrDefault(c => c.Result.Origin == chosen) ?? Clocks.FirstOrDefault(c => c.Result.IsOffsetCertain) ?? Clocks.FirstOrDefault(c => !c.Result.IsReference) ?? Clocks.FirstOrDefault();
    }

    partial void OnSelectedChanged(ClockRow? value)
    {
        SelectedResult = value?.Result;
        Drift = value?.Result.Path.LastOrDefault() is { Points.Count: >= 10 } pair ? pair : null;
        Examples = value is null || Analysis.Clocks.Count == 0 ? [] : ClockComparison.Examples(Analysis, value.Result.Origin, _session.Workspace.Clocks.Grouping, SourceNames(), MaxExamples);
        SelectedExample = Examples.FirstOrDefault();
        ShowComparison();
    }

    partial void OnSelectedResultChanged(ClockResult? value)
    {
        if (value is not null && Selected?.Result != value)
        {
            Selected = Clocks.FirstOrDefault(c => c.Result == value);
        }
    }

    partial void OnSelectedExampleChanged(Transaction? value) => ShowComparison();

    partial void OnSelectedFindingChanged(ClockFindingRow? value)
    {
        SelectedEntry = null;
        if (value is not null && Clocks.FirstOrDefault(c => Same(c.Result.Origin, value.Finding.Origin)) is { } clock)
        {
            Selected = clock;
        }
    }

    /// <summary>Shows corrections in use, and for the selected clock the suggestion when nothing is set.</summary>
    private async void ShowComparison()
    {
        if (SelectedExample is not { } example || Selected is not { } row)
        {
            Comparison = ClockComparison.Empty;
            ComparisonNote = "No transaction contains this clock together with another one.";
            return;
        }

        var preview = Corrections.ToList();
        var isPreview = !row.HasCorrection && row.Result.SuggestedCorrection is not null;
        if (isPreview)
        {
            preview.Add(new ClockCorrection(row.Result.Origin, row.Result.SuggestedCorrection!.Value));
        }

        ComparisonNote = isPreview ? $"Preview with the suggested correction {row.Suggestion}. It is not in use until you approve it."
            : preview.Count > 0 ? "With the corrections of this workspace." : "No correction is set or suggested, so both times are equal.";
        var names = SourceNames();
        var grouping = _session.Workspace.Clocks.Grouping;
        await _comparing.ShowAsync(() => ClockComparison.Build(example, grouping, names, RecordClock.Create(new RelationshipSettings { ClockCorrections = preview }, names)), c => Comparison = c);
    }

    [RelayCommand]
    private void OpenEvidence()
    {
        if (SelectedFinding is { Finding.Records: { Count: > 0 } records } row)
        {
            _results.Load(records.OrderBy(e => e.Timestamp ?? DateTimeOffset.MaxValue).ToList(), _results.Accuracy, _results.AccuracyReason);
            _navigation.NavigateTo<LogExplorerViewModel>().ShowLoaded($"{records.Count:N0} original records of: {row.Finding.Title}");
        }
    }

    [RelayCommand]
    private async Task AddToNotesAsync()
    {
        if (SelectedFinding is not { Finding: var finding })
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        await _session.SaveNoteAsync(new InvestigationNote
        {
            Id = Guid.NewGuid().ToString("N"), CreatedAt = now, UpdatedAt = now,
            Text = string.Join(Environment.NewLine, [finding.Title, finding.Explanation, $"Evidence: {finding.Evidence}, {finding.Samples:N0} samples, {finding.Rejected:N0} rejected.", .. finding.Limitations]),
        });
        SetStatus("Added to the investigation notes.", StatusKind.Success);
    }

    [RelayCommand] private void GoExplorer() => _navigation.NavigateTo<LogExplorerViewModel>();

    // ---- Settings ----------------------------------------------------------------------------------------------

    partial void OnSelectedReferenceChanged(string value) => _ = SaveSettingAsync(c => c with { Reference = value == Automatic ? null : value });

    partial void OnGroupingChanged(ClockGrouping value) => _ = SaveSettingAsync(c => c with { Grouping = value, Reference = null });

    private async Task SaveSettingAsync(Func<ClockSettings, ClockSettings> change)
    {
        if (_loading || _session.Current is null)
        {
            return;
        }

        await _session.UpdateAsync(w => w with { Clocks = change(w.Clocks) });
        await EnsureAnalyzedAsync();
    }

    [RelayCommand] private void AddEventRule() => EventRules.Add(new ClockEventRuleItem(ClockEventPhase.RequestSent, string.Empty));

    [RelayCommand] private void RemoveEventRule(ClockEventRuleItem? rule) => EventRules.Remove(rule!);

    [RelayCommand]
    private void RestoreEventRules() => Fill(ClockEventRule.Standard);

    [RelayCommand]
    private async Task SaveEventRulesAsync()
    {
        foreach (var rule in EventRules)
        {
            rule.Error = _expressions.Validate(rule.Condition);
        }

        SettingsMessage = EventRules.Any(r => r.Error is not null) ? "Not saved. Correct the marked conditions first." : null;
        if (SettingsMessage is null)
        {
            var rules = EventRules.Select(r => new ClockEventRule(r.Phase, r.Condition.Trim())).ToList();
            await SaveSettingAsync(c => c with { EventRules = rules });
            SettingsMessage = "Saved.";
        }
    }

    private void Fill(IEnumerable<ClockEventRule> rules)
    {
        EventRules.Clear();
        foreach (var rule in rules)
        {
            EventRules.Add(new ClockEventRuleItem(rule.Phase, rule.Condition));
        }
    }

    private void LoadSettings()
    {
        _loading = true;
        var settings = _session.Current?.Clocks ?? new ClockSettings();
        Grouping = settings.Grouping;
        Fill(settings.EventRules);
        SettingsMessage = null;
        _loading = false;
    }

    private void SetStatus(string message, StatusKind kind)
    {
        Status = message;
        StatusKind = kind;
    }
}
