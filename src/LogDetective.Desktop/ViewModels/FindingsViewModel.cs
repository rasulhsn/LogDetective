using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Detection;
using LogDetective.Application.Fields;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels.Builder;
using LogDetective.Desktop.ViewModels.Investigation;
using LogDetective.Domain.Analysis;
using LogDetective.Domain.Detection;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.Logging;

namespace LogDetective.Desktop.ViewModels;

/// <summary>A finding in the list.</summary>
public sealed partial class FindingRow(Finding finding) : ObservableObject
{
    public Finding Finding { get; } = finding;

    public string Basis => Describe(Finding.Basis);

    public StatusKind Kind => Finding.Severity switch
    {
        FindingSeverity.Critical => StatusKind.Error,
        FindingSeverity.Warning => StatusKind.Warning,
        _ => StatusKind.Neutral,
    };

    /// <summary>Whether the finding goes into a report.</summary>
    [ObservableProperty] private bool isIncluded = finding.Severity != FindingSeverity.Information;

    public string BasisHelp => Finding.Basis switch
    {
        FindingBasis.Observed => "Observed: the records say this directly.",
        FindingBasis.Statistical => "Statistical: the numbers are unusual. This can have harmless reasons.",
        _ => "Suspected cause: an explanation that fits the records. It is not proven.",
    };

    public static string Describe(FindingBasis basis) => basis switch
    {
        FindingBasis.Observed => "Observed",
        FindingBasis.Statistical => "Statistical",
        _ => "Suspected cause",
    };
}

public sealed partial class DetectorSettingRow(DetectorSetting setting, string value) : EditNode
{
    public DetectorSetting Setting => setting;

    public string Tip => $"{setting.Help}. Default: {setting.Default}";

    public bool IsLong => setting.Kind == DetectorSettingKind.Expression;

    [ObservableProperty] private string value = value;
}

/// <summary>Switch, thresholds and windows of one detector.</summary>
public sealed partial class DetectorItem : EditNode
{
    public DetectorItem(IDetector detector, DetectorSettings? stored)
    {
        Detector = detector;
        isEnabled = stored?.IsEnabled ?? true;
        Settings = detector.Settings.Select(s => Own(new DetectorSettingRow(s, stored?.Values.GetValueOrDefault(s.Key) ?? s.Default))).ToList();
    }

    public IDetector Detector { get; }

    public IReadOnlyList<DetectorSettingRow> Settings { get; }

    [ObservableProperty] private bool isEnabled;

    [RelayCommand]
    private void Reset()
    {
        IsEnabled = true;
        foreach (var setting in Settings)
        {
            setting.Value = setting.Setting.Default;
        }
    }

    /// <summary>Only what differs from the defaults, so later versions can improve the defaults. Null when nothing does.</summary>
    /// <exception cref="FormatException">A value is not valid.</exception>
    public DetectorSettings? ToSettings()
    {
        var changed = Settings.Where(s => s.Value.Trim() is { Length: > 0 } v && v != s.Setting.Default).ToDictionary(s => s.Setting.Key, s => s.Value.Trim());
        _ = new DetectorValues(Detector, changed);
        return IsEnabled && changed.Count == 0 ? null : new DetectorSettings { DetectorId = Detector.Id, IsEnabled = IsEnabled, Values = changed };
    }
}

/// <summary>Automatic checks of the records in the Log Explorer: detectors, the user's rules and message patterns.</summary>
public sealed partial class FindingsViewModel : ObservableObject, INavigationAware, IRunnablePage
{
    private const string All = "All";

    private readonly DetectionEngine _engine;
    private readonly ResultsStore _results;
    private readonly WorkspaceSession _session;
    private readonly NavigationService _navigation;
    private readonly InvestigationViewModel _investigation;
    private readonly ILogger<FindingsViewModel> _logger;
    private List<FindingRow> _all = [];
    private IReadOnlyList<LogTemplate> _templates = [];
    private (int, int, object?, object?) _analyzed;

    public FindingsViewModel(
        DetectionEngine engine, ResultsStore results, WorkspaceSession session, NavigationService navigation, InvestigationViewModel investigation, ILogger<FindingsViewModel> logger)
    {
        _engine = engine;
        _results = results;
        _session = session;
        _navigation = navigation;
        _investigation = investigation;
        _logger = logger;
        session.WorkspaceSwitched += (_, _) => LoadDetectors();
        LoadDetectors();
    }

    public BatchObservableCollection<FindingRow> Findings { get; } = [];

    public ObservableCollection<OutcomeCount> Groups { get; } = [];

    public BatchObservableCollection<LogTemplate> Templates { get; } = [];

    public ObservableCollection<DetectorItem> Detectors { get; } = [];

    /// <summary>Every finding of the last run, without the filter.</summary>
    public IReadOnlyList<FindingRow> AllFindings => _all;

    [ObservableProperty] private OutcomeCount? selectedGroup;
    [ObservableProperty] private FindingRow? selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail))]
    private LogEntry? selectedEntry;

    [ObservableProperty] private LogTemplate? selectedTemplate;
    [ObservableProperty] private string templateFilter = string.Empty;
    [ObservableProperty] private bool isRunning;
    [ObservableProperty] private bool isEmpty = true;
    [ObservableProperty] private string status = string.Empty;
    [ObservableProperty] private StatusKind statusKind = StatusKind.Neutral;
    [ObservableProperty] private IReadOnlyList<string> notes = [];
    [ObservableProperty] private string? settingsMessage;
    [ObservableProperty] private string? settingsProblem;

    public LogDetailViewModel? Detail => SelectedEntry is { } entry ? new LogDetailViewModel(entry, SourceNameConverter.NameOf(entry.SourceId), _session.Clock) : null;

    public void OnNavigatedTo()
    {
        if (!IsRunning)
        {
            _ = EnsureAnalyzedAsync();
        }
    }

    /// <summary>Waits for a running analysis and analyzes again when the records, checks or rules have changed since.</summary>
    public async Task EnsureAnalyzedAsync()
    {
        await (AnalyzeCommand.ExecutionTask ?? Task.CompletedTask);
        if (_analyzed != Current())
        {
            await AnalyzeCommand.ExecuteAsync(null);
        }
    }

    private (int, int, object?, object?) Current() => (_results.Version, _results.Entries.Count, _session.Current?.Detectors, _session.Current?.DetectionRules);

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
        SetStatus($"Checking {entries.Length:N0} records…", StatusKind.Running);
        try
        {
            var report = await Task.Run(() => _engine.RunAsync(entries, workspace, cancellationToken), cancellationToken);
            _all = report.Findings.Select(f => new FindingRow(f)).ToList();
            _templates = report.Templates;
            Groups.Clear();
            Groups.Add(new OutcomeCount(All, _all.Count, StatusKind.Neutral));
            foreach (var group in _all.GroupBy(f => f.Basis).OrderBy(g => g.First().Finding.Basis))
            {
                Groups.Add(new OutcomeCount(group.Key, group.Count(), StatusKind.Neutral));
            }

            SelectedGroup = Groups[0];
            Selected = Findings.FirstOrDefault();
            FilterTemplates();
            Notes =
            [
                .. _results.Accuracy is ResultAccuracy.Partial ? [_results.AccuracyReason ?? "The loaded records are incomplete. Gaps, counts and shares can be wrong for that reason alone."] : Array.Empty<string>(),
                .. report.Notes, .. report.Runs.Where(r => r.Problem is not null).Select(r => $"{r.Name}: {r.Problem}"),
            ];
            _analyzed = state;
            SetStatus($"{CountedConverter.Of(_all.Count, "finding")} from {CountedConverter.Of(report.Runs.Count, "check")} of {entries.Length:N0} records.", StatusKind.Success);
        }
        catch (OperationCanceledException)
        {
            SetStatus("The analysis was cancelled.", StatusKind.Warning);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Detection failed");
            SetStatus("The analysis failed. Details are in the diagnostic log.", StatusKind.Error);
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand]
    private void OpenEvidence()
    {
        if (Selected is { Finding.Evidence: { Count: > 0 } evidence } row)
        {
            _results.Load(evidence, _results.Accuracy, _results.AccuracyReason);
            _navigation.NavigateTo<LogExplorerViewModel>().ShowLoaded(
                $"{evidence.Count:N0}{(row.Finding.EvidenceCount > evidence.Count ? $" of {row.Finding.EvidenceCount:N0}" : string.Empty)} records of: {row.Finding.Title}");
        }
    }

    /// <summary>Opens the transaction of the selected record in the visual investigation.</summary>
    [RelayCommand]
    private async Task InvestigateAsync()
    {
        if ((SelectedEntry ?? Selected?.Finding.Evidence.FirstOrDefault()) is not { } entry)
        {
            return;
        }

        _navigation.NavigateTo<InvestigationViewModel>();
        await _investigation.EnsureAnalyzedAsync();

        _investigation.SelectRecord(entry);
    }

    [RelayCommand]
    private async Task AddToNotesAsync()
    {
        if (Selected is { } row)
        {
            var now = DateTimeOffset.UtcNow;
            await _session.SaveNoteAsync(new InvestigationNote
            {
                Id = Guid.NewGuid().ToString("N"), CreatedAt = now, UpdatedAt = now,
                Text = $"{row.Finding.Title}{Environment.NewLine}{row.Finding.Description}{Environment.NewLine}({row.Basis}, {row.Finding.DetectorName})",
            });
            SetStatus("Added to the investigation notes.", StatusKind.Success);
        }
    }

    [RelayCommand]
    private async Task SaveDetectorsAsync()
    {
        SettingsMessage = SettingsProblem = null;
        var settings = new List<DetectorSettings>();
        foreach (var item in Detectors)
        {
            try
            {
                item.Error = null;
                if (item.ToSettings() is { } changed)
                {
                    settings.Add(changed);
                }
            }
            catch (FormatException ex)
            {
                item.Error = ex.Message;
                SettingsProblem = "Not saved. Correct the marked values first.";
            }
        }

        if (SettingsProblem is null)
        {
            await _session.UpdateAsync(w => w with { Detectors = settings });
            SettingsMessage = "Saved.";
            await AnalyzeCommand.ExecuteAsync(null);
        }
    }

    partial void OnSelectedGroupChanged(OutcomeCount? value)
    {
        if (value is not null)
        {
            Findings.ReplaceWith(value.Outcome == All ? _all : _all.Where(f => f.Basis == value.Outcome));
        }
    }

    partial void OnSelectedChanged(FindingRow? value) => SelectedEntry = null;

    partial void OnSelectedTemplateChanged(LogTemplate? value) => SelectedEntry = value?.Example;

    partial void OnTemplateFilterChanged(string value) => FilterTemplates();

    private void FilterTemplates() => Templates.ReplaceWith(_templates.Where(t => t.Text.Contains(TemplateFilter, StringComparison.OrdinalIgnoreCase)));

    private void LoadDetectors()
    {
        Detectors.Clear();
        SettingsMessage = SettingsProblem = null;
        foreach (var detector in _engine.Detectors)
        {
            Detectors.Add(new DetectorItem(detector, _session.Current?.Detectors.LastOrDefault(d => d.DetectorId == detector.Id)));
        }
    }

    private void SetStatus(string message, StatusKind kind)
    {
        Status = message;
        StatusKind = kind;
    }
}
