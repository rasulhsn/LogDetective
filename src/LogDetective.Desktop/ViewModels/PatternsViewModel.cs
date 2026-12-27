using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Common;
using LogDetective.Application.Definitions;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Sequences;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels.Definitions;
using LogDetective.Domain.Sequences;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.Logging;

namespace LogDetective.Desktop.ViewModels;

/// <summary>One observed sequence in the result list.</summary>
public sealed record PatternMatchRow(SequenceMatch Match, string Key, string Outcome, StatusKind Kind, string Steps, string Missing)
{
    public static PatternMatchRow From(SequenceMatch match) => new(
        match, string.Join(", ", match.Key), SequenceMatchViewModel.Describe(match.Outcome),
        match.Outcome switch
        {
            SequenceOutcome.Complete => StatusKind.Success,
            SequenceOutcome.Open => StatusKind.Neutral,
            SequenceOutcome.OutOfOrder or SequenceOutcome.Duplicate => StatusKind.Warning,
            _ => StatusKind.Error,
        },
        $"{match.Steps.Count(s => s.Role != EventRole.Forbidden && s.Events.Count > 0)} of {match.Steps.Count(s => s.Role != EventRole.Forbidden)}",
        string.Join(", ", match.Missing));
}

/// <summary>A result state with its number, used to filter the list.</summary>
public sealed record OutcomeCount(string Outcome, int Count, StatusKind Kind)
{
    public string Text => $"{Outcome} ({Count:N0})";
}

/// <summary>The pattern designer: saved patterns, their editor, and the sequences found in logs or in a live view.</summary>
public sealed partial class PatternsViewModel : DefinitionListViewModel<SequencePattern, SequencePatternItem>, INavigationAware, IRunnablePage
{
    private const string AllOutcomes = "All";
    private static readonly TimeSpan LiveInterval = TimeSpan.FromSeconds(2);

    private readonly DefinitionValidator _validator;
    private readonly LdqlRunner _runner;
    private readonly ResultsStore _results;
    private readonly NavigationService _navigation;
    private readonly ILogger<PatternsViewModel> _logger;
    private List<PatternMatchRow> _all = [];

    public PatternsViewModel(
        WorkspaceSession session, IDialogService dialogs, DefinitionValidator validator, LdqlRunner runner, ResultsStore results, NavigationService navigation,
        ILogger<PatternsViewModel> logger) : base(session, dialogs)
    {
        _validator = validator;
        _runner = runner;
        _results = results;
        _navigation = navigation;
        _logger = logger;
    }

    public override string Title => "Patterns";

    public override string Help => "Describe how a process should run. Log Detective then finds the ones that are complete, incomplete, late or out of order.";

    public IReadOnlyList<PatternTemplate> Templates => SequencePatterns.Templates;

    public BatchObservableCollection<PatternMatchRow> Matches { get; } = [];

    public ObservableCollection<OutcomeCount> Outcomes { get; } = [];

    public ObservableCollection<string> Problems { get; } = [];

    public ObservableCollection<string> Notes { get; } = [];

    [ObservableProperty] private OutcomeCount? selectedOutcome;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MatchDetail), nameof(EntryDetail))]
    private PatternMatchRow? selectedMatch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EntryDetail))]
    private SequenceStepRow? selectedStep;

    public SequenceMatchViewModel? MatchDetail => SelectedMatch is { } row ? new SequenceMatchViewModel(row.Match) : null;

    public LogDetailViewModel? EntryDetail => SelectedStep?.Entry is { } entry ? new LogDetailViewModel(entry, SourceNameConverter.NameOf(entry.SourceId)) : null;

    [ObservableProperty] private bool isRunning;

    /// <summary>True while the pattern is checked again and again against the live tail of the Log Explorer.</summary>
    [ObservableProperty] private bool isLive;

    protected override string Kind => "sequence-patterns";

    public void OnNavigatedTo() => EnsureLoaded();

    protected override IReadOnlyList<SequencePattern> Read(Workspace workspace) => workspace.SequencePatterns;

    protected override Workspace Write(Workspace workspace, IReadOnlyList<SequencePattern> items) => workspace with { SequencePatterns = items };

    protected override string IdOf(SequencePattern item) => item.Id;

    protected override SequencePattern CreateNew(string id) => FromTemplate(Templates[0], id) with { Name = "New pattern" };

    protected override SequencePattern Copy(SequencePattern item, string id, string? name = null) => item with { Id = id, Name = name ?? item.Name, Version = 1, History = [] };

    protected override SequencePatternItem Edit(SequencePattern item) => new(item);

    protected override IReadOnlyList<string> Validate(SequencePattern item) => _validator.Validate(item);

    protected override SequencePattern Prepare(SequencePattern item, SequencePattern? stored) => stored is null
        ? item with { UpdatedAt = DateTimeOffset.UtcNow }
        : stored.Revise(item.Definition, item.Filter, DateTimeOffset.UtcNow) with { Name = item.Name, Description = item.Description };

    protected override void OnSaved(SequencePatternItem item, SequencePattern stored) => item.ShowStored(stored);

    [RelayCommand]
    private void UseTemplate(PatternTemplate? template)
    {
        if (template is not null)
        {
            Add(FromTemplate(template, Guid.NewGuid().ToString("N")));
        }
    }

    private static SequencePattern FromTemplate(PatternTemplate template, string id) =>
        new() { Id = id, Name = template.Name, Description = template.Description, Definition = template.Definition };

    // ---- Running -----------------------------------------------------------------------------------------------

    /// <summary>Searches every enabled source.</summary>
    ICommand IRunnablePage.RunPage => RunCommand;

    ICommand IRunnablePage.CancelPage => RunCancelCommand;

    [RelayCommand(IncludeCancelCommand = true)]
    private Task RunAsync(CancellationToken cancellationToken) => SearchAsync("every enabled source", async (query, sources) =>
    {
        var rows = new List<LdqlRow>();
        var report = await _runner.RunAsync(query, sources, _ => { }, rows.AddRange,
            p => Report($"Searching… {p.RecordsRead:N0} records read, {DurationText.Humanize(p.Elapsed)}", StatusKind.Running), cancellationToken);
        return (rows, report);
    });

    /// <summary>Searches the records shown in the Log Explorer.</summary>
    [RelayCommand]
    private Task RunOnLoadedAsync() => SearchAsync("the records in the Log Explorer", async (query, sources) =>
    {
        var result = await _runner.EvaluateAsync(query, _results.Entries.ToArray(), sources, CancellationToken.None);
        return (result.Rows, result.Report);
    });

    [RelayCommand]
    private void OpenAsQuery()
    {
        if (BuildQuery() is { } query)
        {
            _ = _navigation.NavigateTo<QueryViewModel>().OpenAsync(query, run: false);
        }
    }

    partial void OnIsLiveChanged(bool value)
    {
        if (value)
        {
            _ = FollowAsync();
        }
    }

    /// <summary>
    /// Evaluates the live view again whenever it has new records. The live view is bounded, so the cost of a round is
    /// bounded too; a process that started before the oldest kept record can be shown as incomplete.
    /// </summary>
    private async Task FollowAsync()
    {
        if (!_results.IsLiveTail)
        {
            IsLive = false;
            Report("Start the live tail in the Log Explorer first.", StatusKind.Warning);
            return;
        }

        var seen = -1L;
        while (IsLive && _results.IsLiveTail)
        {
            var current = _results.Entries.Count == 0 ? 0 : _results.Entries[^1].GetHashCode() + ((long)_results.Entries.Count << 32);
            if (current != seen)
            {
                seen = current;
                await RunOnLoadedAsync();
                if (StatusKind == StatusKind.Error)
                {
                    break;
                }
            }

            await Task.Delay(LiveInterval);
        }

        IsLive = false;
    }

    private string? BuildQuery()
    {
        if (Selected is not SequencePatternItem item)
        {
            Report("Create or select a pattern first.", StatusKind.Warning);
            return null;
        }

        try
        {
            var definition = item.ToDefinition();
            item.Problems = _validator.Validate(definition);
            if (item.Problems.Count == 0)
            {
                return SequencePatterns.ToQuery(definition);
            }
        }
        catch (FormatException ex)
        {
            item.Problems = [ex.Message];
        }

        Report("The pattern cannot be used yet. Correct the problems first.", StatusKind.Error);
        return null;
    }

    private async Task SearchAsync(string where, Func<string, IReadOnlyList<LogSource>, Task<(IReadOnlyList<LdqlRow> Rows, LdqlReport Report)>> run)
    {
        if (IsRunning || BuildQuery() is not { } query)
        {
            return;
        }

        IsRunning = true;
        try
        {
            var (rows, report) = await run(query, Session.Sources.Where(s => s.Source.IsEnabled).Select(s => s.Source).ToList());
            Show(rows.Select(r => r.Detail).OfType<SequenceMatch>().Select(PatternMatchRow.From).ToList());
            Replace(Problems, report.IncompleteReasons);
            Replace(Notes, report.Notes);
            Report($"{CountedConverter.Of(_all.Count, "sequence")} in {where}, {report.RecordsRead:N0} records, {DurationText.Humanize(report.Duration)}" + (report.IsComplete ? "." : " — the result is incomplete."),
                report.IsComplete ? StatusKind.Success : StatusKind.Warning);
        }
        catch (OperationCanceledException)
        {
            Report("The search was cancelled.", StatusKind.Warning);
        }
        catch (LdqlException ex)
        {
            Report(ex.Diagnostics[0].Message, StatusKind.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Pattern search failed");
            Report(SensitiveDataDetector.Mask(ex.Message), StatusKind.Error);
        }
        finally
        {
            IsRunning = false;
        }
    }

    private void Show(List<PatternMatchRow> rows)
    {
        var outcome = SelectedOutcome?.Outcome;
        var match = SelectedMatch?.Match;
        _all = rows;
        Replace(Outcomes, rows.GroupBy(r => (r.Outcome, r.Kind)).OrderByDescending(g => g.Count()).Select(g => new OutcomeCount(g.Key.Outcome, g.Count(), g.Key.Kind))
            .Prepend(new OutcomeCount(AllOutcomes, rows.Count, StatusKind.Neutral)));
        SelectedOutcome = Outcomes.FirstOrDefault(o => o.Outcome == outcome) ?? Outcomes[0];

        // The same sequence stays selected while a live view changes.
        SelectedMatch = match is null ? null : Matches.FirstOrDefault(m => m.Match.Start == match.Start && m.Match.Key.SequenceEqual(match.Key));
    }

    partial void OnSelectedOutcomeChanged(OutcomeCount? value)
    {
        if (value is not null)
        {
            Matches.ReplaceWith(value.Outcome == AllOutcomes ? _all : _all.Where(m => m.Outcome == value.Outcome));
        }
    }

    partial void OnSelectedMatchChanged(PatternMatchRow? value) => SelectedStep = null;

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}
