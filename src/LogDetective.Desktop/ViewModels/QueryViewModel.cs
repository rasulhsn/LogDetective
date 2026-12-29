using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Common;
using LogDetective.Application.Export;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Editing;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Application.Sequences;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels.Builder;
using LogDetective.Desktop.ViewModels.Quality;
using LogDetective.Domain.Analysis;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.Logging;

namespace LogDetective.Desktop.ViewModels;

/// <summary>A line of the execution plan.</summary>
public sealed record PlanStep(string Title, string Description, string Place, IReadOnlyList<string> Notes);

/// <summary>The LDQL page: text editor, visual builder, plan and results.</summary>
public sealed partial class QueryViewModel : ObservableObject, INavigationAware, IRunnablePage
{
    private const string LdqlCategory = "LDQL";

    private readonly LdqlEngine _engine;
    private readonly LdqlRunner _runner;
    private readonly WorkspaceSession _session;
    private readonly ResultsStore _results;
    private readonly IDialogService _dialogs;
    private readonly SettingsState _settings;
    private readonly NavigationService _navigation;
    private readonly ILogger<QueryViewModel> _logger;
    private readonly Debounce _analysis = new(TimeSpan.FromMilliseconds(250));
    private LdqlReport? _report;
    private bool _fromBuilder;

    public QueryViewModel(
        LdqlEngine engine, LdqlRunner runner, CompletionProvider completion, WorkspaceSession session, ResultsStore results, IDialogService dialogs,
        SettingsState settings, NavigationService navigation, ILogger<QueryViewModel> logger)
    {
        _engine = engine;
        _runner = runner;
        _session = session;
        _results = results;
        _dialogs = dialogs;
        _settings = settings;
        _navigation = navigation;
        _logger = logger;
        CompletionSource = (text, caret) => completion.Complete(text, caret, new CompletionContext(Sources, SampledFields()));
        Builder.TextChanged += (_, text) =>
        {
            _fromBuilder = true;
            Text = text;
            _fromBuilder = false;
        };
        session.WorkspaceSwitched += (_, _) => Analyze();
    }

    public WorkspaceSession Session => _session;

    public QueryBuilderViewModel Builder { get; } = new();

    public Func<string, int, CompletionResult> CompletionSource { get; }

    public IReadOnlyList<QueryTemplate> Templates => QueryTemplates.All;

    public BatchObservableCollection<LdqlRow> Rows { get; } = [];

    /// <summary>The query that returned the rows; the text can have been edited since.</summary>
    public string ResultText { get; private set; } = string.Empty;

    public ObservableCollection<PlanStep> Plan { get; } = [];

    public ObservableCollection<string> Problems { get; } = [];

    public ObservableCollection<string> Notes { get; } = [];

    [ObservableProperty]
    private string text = QueryTemplates.All[0].Text.ReplaceLineEndings();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrors))]
    private IReadOnlyList<LdqlDiagnostic> diagnostics = [];

    public bool HasErrors => Diagnostics.Any(d => d.Severity == LdqlSeverity.Error);

    /// <summary>True while the visual builder is shown instead of the text.</summary>
    [ObservableProperty]
    private bool isVisual;

    [ObservableProperty]
    private IReadOnlyList<LdqlColumn> columns = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail), nameof(SequenceDetail))]
    private LdqlRow? selectedRow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail))]
    private SequenceStepRow? selectedStep;

    public LogDetailViewModel? Detail => (SelectedStep?.Entry ?? SelectedRow?.Entry) is { } entry
        ? new LogDetailViewModel(entry, SourceNameConverter.NameOf(entry.SourceId))
        : null;

    public SequenceMatchViewModel? SequenceDetail => SelectedRow?.Detail is SequenceMatch match ? new SequenceMatchViewModel(match) : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    private bool isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    private bool hasRun;

    /// <summary>True only when a complete result has no rows, so an interrupted query is never presented as "nothing found".</summary>
    public bool ShowEmpty => HasRun && !IsRunning && Rows.Count == 0 && _report is { IsComplete: true };

    [ObservableProperty]
    private string status = "Write a query and run it with Ctrl+Enter. Ctrl+Space shows suggestions.";

    [ObservableProperty]
    private StatusKind statusKind = StatusKind.Neutral;

    private IReadOnlyList<LogSource> Sources => _session.Sources.Where(s => s.Source.IsEnabled).Select(s => s.Source).ToList();

    public void OnNavigatedTo() => Analyze();

    /// <summary>Shows a query from the sidebar or another page.</summary>
    public async Task OpenAsync(string query, bool run)
    {
        Text = query.ReplaceLineEndings();
        Analyze();
        if (run && !HasErrors)
        {
            await RunCommand.ExecuteAsync(null);
        }
    }

    partial void OnTextChanged(string value)
    {
        if (IsVisual && !_fromBuilder)
        {
            LoadBuilder();
        }

        _analysis.Run(Analyze);
    }

    partial void OnIsVisualChanged(bool value)
    {
        if (value)
        {
            LoadBuilder();
        }
    }

    partial void OnSelectedRowChanged(LdqlRow? value) => SelectedStep = null;

    private void LoadBuilder()
    {
        var parsed = Parser.Parse(Text);
        if (parsed.HasErrors)
        {
            // The builder cannot show a query it cannot read, and must not overwrite it.
            IsVisual = false;
            SetStatus($"Correct the query before opening the visual builder. {parsed.Diagnostics[0]}", StatusKind.Error);
            return;
        }

        Builder.Load(parsed.Query, Sources.Select(s => s.Name).ToList());
    }

    private void Analyze()
    {
        var analysis = _engine.Analyze(Text, Sources, _runner.Limits);
        Diagnostics = analysis.Diagnostics;
        Plan.Clear();
        if (analysis.Plan is { } plan)
        {
            ShowPlan(plan);
        }
    }

    private void ShowPlan(LdqlPlan plan)
    {
        foreach (var (source, sourcePlan) in plan.Sources)
        {
            Plan.Add(new PlanStep($"Read {source.Name}", LogExplorerViewModel.DescribePlan(sourcePlan), LogExplorerViewModel.DescribeMode(sourcePlan), sourcePlan.Notes));
        }

        foreach (var stage in plan.Stages)
        {
            Plan.Add(new PlanStep(stage.Name, stage.Description, "On this computer", stage.HoldsRows ? ["Keeps data in memory; no row is returned before all records were read."] : []));
        }
    }

    // ---- Execution ---------------------------------------------------------------------------------------------

    ICommand IRunnablePage.RunPage => RunCommand;

    ICommand IRunnablePage.CancelPage => RunCancelCommand;

    ICommand? IRunnablePage.ExportPage => ExportCommand;

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var query = Text;
        Analyze();
        if (HasErrors)
        {
            SetStatus($"The query has errors. {Diagnostics.First(d => d.Severity == LdqlSeverity.Error)}", StatusKind.Error);
            return;
        }

        ResultText = query;
        Rows.Clear();
        Problems.Clear();
        Notes.Clear();
        SelectedRow = null;
        _report = null;
        HasRun = true;
        IsRunning = true;
        SetStatus("Running…", StatusKind.Running);
        try
        {
            _ = RecordHistoryAsync(query);
            _report = await _runner.RunAsync(query, Sources, p => Columns = p.Columns, Rows.AddRange,
                p => SetStatus($"Running… {p.RecordsRead:N0} records read, {Rows.Count:N0} rows, {DurationText.Humanize(p.Elapsed)}", StatusKind.Running), cancellationToken);
            foreach (var reason in _report.IncompleteReasons)
            {
                Problems.Add(reason);
            }

            foreach (var note in _report.Notes)
            {
                Notes.Add(note);
            }

            SetStatus($"{CountedConverter.Of(_report.Rows, "row")} from {_report.RecordsRead:N0} records in {DurationText.Humanize(_report.Duration)}" +
                      (_report.IsComplete ? "." : " — the result is incomplete."), _report.IsComplete ? StatusKind.Success : StatusKind.Warning);
        }
        catch (OperationCanceledException)
        {
            Problems.Add("The query was cancelled. Rows received before that are shown.");
            SetStatus($"Cancelled. {Rows.Count:N0} rows were received.", StatusKind.Warning);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "LDQL query failed");
            Problems.Add(SensitiveDataDetector.Mask(ex.Message));
            SetStatus("The query failed.", StatusKind.Error);
        }
        finally
        {
            IsRunning = false;
        }
    }

    private async Task RecordHistoryAsync(string query)
    {
        try
        {
            await _session.RecordQueryAsync(new QueryDefinition { Ldql = query });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Query history could not be saved");
        }
    }

    // ---- Editing -----------------------------------------------------------------------------------------------

    [RelayCommand]
    private void Format()
    {
        var parsed = Parser.Parse(Text);
        if (parsed.HasErrors)
        {
            SetStatus($"A query with syntax errors cannot be formatted. {parsed.Diagnostics[0]}", StatusKind.Error);
            return;
        }

        if (Classifier.Classify(Text).Any(s => s.Class == TokenClass.Comment) &&
            !_dialogs.Confirm("Format query", "Formatting removes the comments in this query. Continue?"))
        {
            return;
        }

        Text = Printer.Print(parsed.Query).ReplaceLineEndings();
    }

    [RelayCommand]
    private void UseTemplate(QueryTemplate? template)
    {
        if (template is not null)
        {
            Text = template.Text.ReplaceLineEndings();
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_dialogs.Prompt("Save query", "Name:", null) is not { } name)
        {
            return;
        }

        await _session.SaveQueryAsync(new SavedQuery
        {
            Id = Guid.NewGuid().ToString("N"), Name = name, Category = LdqlCategory, Definition = new QueryDefinition { Ldql = Text }, CreatedAt = DateTimeOffset.UtcNow,
        });
        SetStatus($"Saved as '{name}'. It is in the sidebar under Saved queries.", StatusKind.Success);
    }

    // ---- Results -----------------------------------------------------------------------------------------------

    /// <summary>Shows the records of the result in the Log Explorer and the analysis pages.</summary>
    [RelayCommand]
    private void OpenInExplorer()
    {
        var entries = Records();
        if (entries.Count == 0)
        {
            return;
        }

        _results.Load(entries, _report is { IsComplete: true } ? ResultAccuracy.ExactLocal : ResultAccuracy.Partial,
            _report is { IsComplete: true } ? null : "The query result is incomplete.");
        _navigation.NavigateTo<LogExplorerViewModel>().ShowLoaded($"{entries.Count:N0} records from an LDQL query.");
    }

    /// <summary>Checks the log quality of the records of the result.</summary>
    [RelayCommand]
    private Task AnalyzeQualityAsync()
    {
        var entries = Records();
        if (entries.Count == 0)
        {
            return Task.CompletedTask;
        }

        return _navigation.NavigateTo<LogQualityViewModel>().AnalyzeAsync(entries, "Result of an LDQL query", _report is { IsComplete: true } ? null : "The query result is incomplete.");
    }

    /// <summary>The records behind the rows. Says so when there are none.</summary>
    private List<LogEntry> Records()
    {
        var entries = Rows.SelectMany(EntriesOf).DistinctBy(e => (e.SourceId, e.RecordId)).ToList();
        if (entries.Count == 0)
        {
            SetStatus(Rows.Count == 0 ? "Run a query that returns records first." : "The rows of this result are summaries. Remove GROUP BY or SELECT to get the records.", StatusKind.Warning);
        }

        return entries;
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (Rows.Count == 0)
        {
            SetStatus("There is nothing to export.", StatusKind.Warning);
            return;
        }

        if (_settings.Current.WarnBeforeSensitiveExport && !_dialogs.Confirm("Export result",
                "The rows can contain sensitive values from the logs. Masking can be switched on in Settings. Export now?"))
        {
            return;
        }

        if (_dialogs.SaveFile("Export result", "CSV (*.csv)|*.csv|JSON Lines (*.jsonl)|*.jsonl", "query-result.csv") is not { } path)
        {
            return;
        }

        try
        {
            var rows = Rows.ToArray();
            var columns = Columns;
            await Task.Run(async () =>
            {
                await using var stream = File.Create(path);
                await TableExport.WriteAsync(columns, rows, stream, LogExportService.FormatFromPath(path), CancellationToken.None);
            });
            SetStatus($"{rows.Length:N0} rows exported.{(_report is { IsComplete: true } ? string.Empty : " The result was incomplete.")}", StatusKind.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError("Export result", ex.Message);
        }
    }

    private static IEnumerable<LogEntry> EntriesOf(LdqlRow row) => row.Entry is { } entry
        ? [entry]
        : row.Detail is SequenceMatch match ? match.Steps.SelectMany(s => s.Events).Select(e => e.Entry) : [];

    /// <summary>Names of source fields in loaded records, so completion can offer them.</summary>
    private List<string> SampledFields() => Rows.Take(100).Select(r => r.Entry).OfType<LogEntry>().Concat(_results.Entries.Take(200))
        .SelectMany(e => e.Attributes.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(300).ToList();

    private void SetStatus(string message, StatusKind kind)
    {
        Status = message;
        StatusKind = kind;
    }
}
