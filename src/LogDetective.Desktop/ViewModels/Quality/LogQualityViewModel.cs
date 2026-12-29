using System.Diagnostics;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Common;
using LogDetective.Application.Quality;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.Logging;

namespace LogDetective.Desktop.ViewModels.Quality;

/// <summary>What the page shows instead of a result.</summary>
public enum QualityPageState
{
    /// <summary>Nothing was analyzed yet.</summary>
    Ready = 0,

    /// <summary>The first records are being read.</summary>
    Loading,

    /// <summary>The scope contains no records, or none could be read.</summary>
    NoRecords,
    Failed,
    Result,
}

/// <summary>Log quality page: chooses what to analyze, runs the analysis and moves between the sections.</summary>
public sealed partial class LogQualityViewModel : ObservableObject, INavigationAware, IRunnablePage
{
    private static readonly TimeSpan LiveInterval = TimeSpan.FromSeconds(2);

    private readonly LogQualityAnalyzer _analyzer;
    private readonly WorkspaceSession _session;
    private readonly ResultsStore _results;
    private readonly LiveRecords _live;
    private readonly LogExplorerViewModel _explorer;
    private readonly NavigationService _navigation;
    private readonly ILogger<LogQualityViewModel> _logger;
    private (int, int) _loaded;
    private bool _isLoadingProfiles;
    private bool _isRestoring;

    public LogQualityViewModel(
        QualityStore store, QualityScopeViewModel scope, QualityReportViewModel report, IEnumerable<QualitySectionViewModel> sections, LogQualityAnalyzer analyzer, WorkspaceSession session,
        ResultsStore results, LiveRecords live, LogExplorerViewModel explorer, NavigationService navigation, ILogger<LogQualityViewModel> logger)
    {
        Store = store;
        Scope = scope;
        Report = report;
        Sections = sections.OrderBy(s => s.Section).ToList();
        _analyzer = analyzer;
        _session = session;
        _results = results;
        _live = live;
        _explorer = explorer;
        _navigation = navigation;
        _logger = logger;
        current = Sections[0];
        store.Requested += Open;
        store.Changed += (_, _) => FollowStore();
        scope.PropertyChanged += (_, _) => RememberChoices();
        store.PropertyChanged += (_, _) => RememberChoices();
        session.WorkspaceSwitched += (_, _) => Restore();
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkspaceSession.Current))
            {
                LoadProfiles();
                _ = FollowProfileAsync();
            }
        };
        Restore();
    }

    public QualityStore Store { get; }

    public QualityScopeViewModel Scope { get; }

    public QualityReportViewModel Report { get; }

    public IReadOnlyList<QualitySectionViewModel> Sections { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSectionVisible), nameof(IsStateVisible))]
    private QualitySectionViewModel current;

    [ObservableProperty] private IReadOnlyList<QualityProfile> profiles = [];
    [ObservableProperty] private QualityProfile? selectedProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSectionVisible), nameof(IsStateVisible), nameof(IsReady), nameof(IsLoading), nameof(HasNoRecords), nameof(HasFailed), nameof(HasResult))]
    private QualityPageState state;

    [ObservableProperty] private bool isRunning;
    [ObservableProperty] private string status = string.Empty;
    [ObservableProperty] private StatusKind statusKind;

    /// <summary>Why the result does not fit the choices above it any more.</summary>
    [ObservableProperty] private string? outdated;

    /// <summary>What the reader of the result must know before anything else.</summary>
    [ObservableProperty] private IReadOnlyList<string> notes = [];

    /// <summary>Reasons when nothing could be analyzed.</summary>
    [ObservableProperty] private string stateReason = string.Empty;

    public bool HasResult => State == QualityPageState.Result;

    public bool IsReady => State == QualityPageState.Ready;

    public bool IsLoading => State == QualityPageState.Loading;

    public bool HasNoRecords => State == QualityPageState.NoRecords;

    public bool HasFailed => State == QualityPageState.Failed;

    public bool IsSectionVisible => HasResult || !Current.NeedsResult;

    public bool IsStateVisible => !IsSectionVisible;

    public QualityCompareViewModel Compare => Sections.OfType<QualityCompareViewModel>().Single();

    ICommand IRunnablePage.RunPage => AnalyzeCommand;

    ICommand IRunnablePage.CancelPage => AnalyzeCancelCommand;

    ICommand? IRunnablePage.ExportPage => Report.ToggleCommand;

    public void OnNavigatedTo()
    {
        Scope.Refresh();
        LoadProfiles();
        CheckOutdated();
        Current.Enter(null);
    }

    // ---- Sections ----------------------------------------------------------------------------------------------

    partial void OnCurrentChanging(QualitySectionViewModel? oldValue, QualitySectionViewModel newValue) => oldValue?.Leave();

    partial void OnCurrentChanged(QualitySectionViewModel value)
    {
        // The list has no selection for a moment while its items are replaced.
        if (value is not null)
        {
            value.Enter(null);
            RememberChoices();
        }
    }

    [RelayCommand] private void GoTo(QualitySection section) => Open(section, null);

    private void Open(QualitySection section, object? target)
    {
        var next = Sections.First(s => s.Section == section);
        Current = next;
        if (target is not null)
        {
            next.Enter(target);
        }
    }

    private void FollowStore()
    {
        ShowBadges();
        if (Store.Analysis is { } analysis && Store.Request is null)
        {
            // A saved result was opened, possibly before anything was analyzed.
            State = QualityPageState.Result;
            Notes = analysis.IsComplete ? [] : analysis.Limitations.Distinct().Take(3).ToList();
            SetStatus("A saved result is shown. It has no examples, because texts of records are not saved.", StatusKind.Neutral);
            CheckOutdated();
        }
    }

    private void ShowBadges()
    {
        var analysis = Store.Analysis;
        foreach (var section in Sections)
        {
            section.Badge = analysis is null ? null : section.Section switch
            {
                QualitySection.Findings => analysis.Score.Findings.ToString("N0"),
                QualitySection.Security => analysis.Findings.Count(f => f.Category == QualityCategory.Security) is > 0 and var n ? n.ToString("N0") : null,
                QualitySection.Services => analysis.Services.Count.ToString("N0"),
                QualitySection.Schema => analysis.Fields.Count.ToString("N0"),
                _ => null,
            };
        }
    }

    // ---- What the user last chose ------------------------------------------------------------------------------

    private void Restore()
    {
        _isRestoring = true;
        AnalyzeCancelCommand.Execute(null);
        Store.Clear();
        Scope.Reset();
        (State, Outdated, Notes) = (QualityPageState.Ready, null, []);
        SetStatus(string.Empty, StatusKind.Neutral);
        var saved = Store.Preferences;
        Store.Framework = saved.Framework;
        Scope.SamplePercent = saved.SamplePercent;
        Scope.QuickRecords = saved.QuickRecords;
        Scope.SelectedMode = Scope.Modes.FirstOrDefault(m => m.Mode.ToString() == saved.Mode) ?? Scope.Modes[1];
        Scope.Select(Enum.TryParse<QualityScopeKind>(saved.Scope, out var kind) && kind != QualityScopeKind.GivenRecords ? kind : QualityScopeKind.SelectedSources);
        if (Sections.FirstOrDefault(s => s.Section.ToString() == saved.Section) is { } section)
        {
            Current = section;
        }

        LoadProfiles();
        _isRestoring = false;
    }

    private void RememberChoices()
    {
        if (!_isRestoring && Scope.SelectedMode is { } mode)
        {
            Store.Remember(p => p with
            {
                Section = Current.Section.ToString(), Scope = Scope.Kind.ToString(), Mode = mode.Mode.ToString(), SamplePercent = Scope.SamplePercent, QuickRecords = Scope.QuickRecords, Framework = Store.Framework,
            });
        }
    }

    private void LoadProfiles()
    {
        var settings = _session.Current?.Quality ?? new QualitySettings();
        var all = QualityProfiles.All(settings);
        var used = QualityProfiles.Selected(settings);
        if (Profiles.SequenceEqual(all) && SelectedProfile == used)
        {
            return;
        }

        _isLoadingProfiles = true;
        Profiles = all;
        SelectedProfile = used;
        _isLoadingProfiles = false;
    }

    partial void OnSelectedProfileChanged(QualityProfile? value)
    {
        if (!_isLoadingProfiles && value is not null && value.Id != _session.Current?.Quality.SelectedProfile)
        {
            _ = _session.UpdateAsync(w => w with { Quality = w.Quality with { SelectedProfile = value.Id } });
        }
    }

    /// <summary>Other weights and limits only need a new calculation. Other settings need the records again.</summary>
    private async Task FollowProfileAsync()
    {
        if (IsRunning || Store.Analysis is not { } analysis || _session.Current is not { } workspace)
        {
            return;
        }

        var (previous, profile) = (Store.Profile, QualityProfiles.Selected(workspace.Quality));
        if (QualityProfiles.Fingerprint(profile) == analysis.ProfileFingerprint)
        {
            CheckOutdated();
            return;
        }

        try
        {
            // A profile can have been changed since a result was saved, so that result cannot be calculated again.
            var isKnown = QualityProfiles.Fingerprint(previous) == analysis.ProfileFingerprint;
            var judged = isKnown ? await Task.Run(() => _analyzer.Rescore(analysis, previous, profile)) : null;
            if (Store.Analysis != analysis)
            {
                return;
            }

            if (judged is not null)
            {
                Store.Show(judged, profile, Store.Request, Store.IsPreview);
                SetStatus($"Judged again with the profile {profile.Name}.", StatusKind.Success);
            }

            CheckOutdated();
        }
        catch (FormatException ex)
        {
            SetStatus(ex.Message, StatusKind.Error);
        }
    }

    private void CheckOutdated()
    {
        Outdated = null;
        if (IsRunning || Store.Analysis is not { } analysis || _session.Current is not { } workspace)
        {
            return;
        }

        if (QualityProfiles.Fingerprint(QualityProfiles.Selected(workspace.Quality)) != analysis.ProfileFingerprint)
        {
            Outdated = $"This result was judged with the profile {analysis.ProfileName} as it was then. Analyze again to use the chosen one.";
        }
        else if (Store.Request is { Records: null } request && request.Sources.Any(s => workspace.FindSource(s.Id) != s))
        {
            Outdated = "A source was changed or removed since this analysis.";
        }
        else if (Store.Request is { Records: not null } && Scope.Kind == QualityScopeKind.LoadedRecords && _loaded != (_results.Version, _results.Entries.Count))
        {
            Outdated = "The Log Explorer shows other records now. This result is about the earlier ones.";
        }
    }

    // ---- Analysis ----------------------------------------------------------------------------------------------

    /// <summary>Analyzes records that another page passes on.</summary>
    public async Task AnalyzeAsync(IReadOnlyList<LogEntry> records, string name, string? limitation)
    {
        _navigation.NavigateTo<LogQualityViewModel>();
        AnalyzeCancelCommand.Execute(null);
        await (AnalyzeCommand.ExecutionTask ?? Task.CompletedTask);
        Scope.Give(records, name, limitation);
        await AnalyzeCommand.ExecuteAsync(null);
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task AnalyzeAsync(CancellationToken cancellationToken)
    {
        QualityRequest request;
        var profile = QualityProfiles.Selected(_session.Workspace.Quality);
        try
        {
            Scope.Refresh();
            request = Scope.Build(profile);
        }
        catch (FormatException ex)
        {
            if (Store.Analysis is null)
            {
                (State, StateReason) = (QualityPageState.NoRecords, ex.Message);
            }

            SetStatus(ex.Message, StatusKind.Warning);
            return;
        }

        IsRunning = true;
        Outdated = null;
        Notes = [];
        _loaded = (_results.Version, _results.Entries.Count);
        if (Store.Analysis is null)
        {
            State = QualityPageState.Loading;
        }

        SetStatus($"Analyzing: {request.Description}…", StatusKind.Running);
        try
        {
            var analysis = request.Mode == QualityMode.Continuous ? await FollowAsync(request, cancellationToken) : await ReadAsync(request, cancellationToken);
            Finish(analysis, request, cancellationToken.IsCancellationRequested);
        }
        catch (OperationCanceledException)
        {
            SetStatus(Store.Analysis is null ? "Cancelled before the first record was read." : "Cancelled. The earlier result is still shown.", StatusKind.Warning);
            State = Store.Analysis is null ? QualityPageState.Ready : State;
        }
        catch (FormatException ex)
        {
            Fail(ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Log quality analysis failed");
            Fail("Something unexpected happened. Details are in the diagnostic log.");
        }
        finally
        {
            IsRunning = false;
        }

        CheckOutdated();
    }

    private void Fail(string message)
    {
        SetStatus($"The analysis failed. {message}", StatusKind.Error);
        if (Store.Analysis is null || Store.IsPreview)
        {
            Store.Clear();
            (State, StateReason) = (QualityPageState.Failed, message);
        }
    }

    private void Finish(QualityAnalysis analysis, QualityRequest request, bool isCancelled)
    {
        if (analysis.Records == 0)
        {
            Store.Clear();
            (State, StateReason) = (QualityPageState.NoRecords, analysis.Limitations.Count > 0 ? string.Join(Environment.NewLine, analysis.Limitations.Distinct().Take(6)) : "The chosen scope contains no records. Choose other sources, a longer period or another service.");
            SetStatus("No records were analyzed.", StatusKind.Warning);
            return;
        }

        Store.Show(analysis, request.Profile, request, isPreview: false);
        State = QualityPageState.Result;
        Notes = analysis.IsComplete ? [] : analysis.Limitations.Distinct().Take(3).ToList();
        var speed = analysis.Duration.TotalSeconds > 0.5 && request.Mode != QualityMode.Continuous ? $" ({ByteText.Format((long)(analysis.Volume.Bytes / analysis.Duration.TotalSeconds))}/s)" : string.Empty;
        SetStatus(isCancelled ? $"Stopped. The result covers {analysis.Records:N0} records."
            : analysis.IsComplete ? $"{analysis.Records:N0} records analyzed in {Seconds(analysis.Duration)}{speed}: {CountedConverter.Of(analysis.Score.Findings, "finding")}."
            : $"{analysis.Records:N0} records analyzed, but the result is not complete.", isCancelled || !analysis.IsComplete ? StatusKind.Warning : StatusKind.Success);
    }

    private static string Seconds(TimeSpan duration) => duration.TotalSeconds < 60 ? $"{duration.TotalSeconds:0.0} s" : duration.ToString(@"h\:mm\:ss");

    private Task<QualityAnalysis> ReadAsync(QualityRequest request, CancellationToken cancellationToken)
    {
        // Created here, so that every report arrives on the UI thread. The analyzer already limits how often it reports.
        var progress = new Progress<QualityProgress>(p =>
        {
            if (!IsRunning || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            SetStatus($"{p.RecordsAnalyzed:N0} records, {ByteText.Format(p.Bytes)}{(p.Source is { } source ? $" · reading {source}" : string.Empty)}…", StatusKind.Running);
            ShowPreview(p.Preview, request);
        });
        return Task.Run(() => _analyzer.AnalyzeAsync(request, progress, cancellationToken), CancellationToken.None);
    }

    private void ShowPreview(QualityAnalysis? preview, QualityRequest request)
    {
        if (preview is { Records: > 0 })
        {
            Store.Show(preview, request.Profile, request, isPreview: true);
            State = QualityPageState.Result;
        }
    }

    /// <summary>
    /// Analyzes the records of the live tail until it ends or the user stops the analysis. The tail runs in the Log Explorer
    /// and is started when it does not run yet.
    /// </summary>
    private async Task<QualityAnalysis> FollowAsync(QualityRequest request, CancellationToken cancellationToken)
    {
        var records = _live.Listen();
        var isOwnTail = !_explorer.IsTailing;
        if (_explorer.HasRecordFilter)
        {
            request = request with { Description = request.Description + ", only records that pass the filters of the Log Explorer" };
        }

        try
        {
            if (isOwnTail)
            {
                _explorer.StartTailCommand.Execute(null);
                if (!_explorer.IsTailing)
                {
                    throw new FormatException(_explorer.StatusText);
                }
            }

            var session = _analyzer.StartSession(request);
            long received = 0;
            var reading = Task.Run(async () =>
            {
                await foreach (var batch in records.ReadAllAsync(cancellationToken))
                {
                    session.Add(batch, cancellationToken);
                    Interlocked.Add(ref received, batch.Count);
                }
            }, CancellationToken.None);

            long shown = 0;
            var pause = LiveInterval;
            while (!reading.IsCompleted)
            {
                SetStatus($"Following {request.Description.ToLowerInvariant()}: {Interlocked.Read(ref received):N0} records. Press Stop to end the analysis.", StatusKind.Running);
                await Task.WhenAny(reading, Task.Delay(pause, cancellationToken));
                if (cancellationToken.IsCancellationRequested || Interlocked.Read(ref received) is var now && now == shown)
                {
                    continue;
                }

                shown = now;
                var watch = Stopwatch.StartNew();
                var preview = await Task.Run(() => session.Current(withOperations: true, CancellationToken.None), CancellationToken.None);
                ShowPreview(preview, request);

                // Much more time for new records than for looking at the old ones.
                pause = TimeSpan.FromTicks(Math.Max(LiveInterval.Ticks, watch.Elapsed.Ticks * 5));
            }

            try
            {
                await reading;
            }
            catch (OperationCanceledException)
            {
                // The user stopped. What was analyzed so far is the result.
            }

            return await Task.Run(() => session.Current(withOperations: true, CancellationToken.None), CancellationToken.None);
        }
        finally
        {
            _live.Complete();
            if (isOwnTail)
            {
                _explorer.StopTailCommand.Execute(null);
            }
        }
    }

    [RelayCommand] private void GoExplorer() => _navigation.NavigateTo<LogExplorerViewModel>();

    [RelayCommand] private void GoSources() => _navigation.NavigateTo<SourceManagerViewModel>();

    private void SetStatus(string message, StatusKind kind)
    {
        Status = message;
        StatusKind = kind;
    }
}
