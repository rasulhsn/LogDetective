using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Detection;
using LogDetective.Application.Masking;
using LogDetective.Application.Quality;
using LogDetective.Desktop.Controls.Charts;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Analysis;
using LogDetective.Domain.Workspaces;
using Microsoft.Extensions.Logging;

namespace LogDetective.Desktop.ViewModels.Quality;

/// <summary>What the finding details need from the application.</summary>
public sealed class FindingActions(
    QualityStore store, QualityEvidenceReader reader, ResultsStore results, WorkspaceSession session, NavigationService navigation, SensitiveDataMasker masker, ILogger<FindingActions> logger)
{
    public QualityStore Store => store;

    /// <summary>Shows the original records in the Log Explorer.</summary>
    /// <returns>What went wrong, or null.</returns>
    public async Task<string?> OpenAsync(string title, IReadOnlyList<QualityEvidence> evidence, CancellationToken cancellationToken)
    {
        // Records that are not in the current results are read again. Records of a live tail are only in memory.
        var loaded = results.Entries.ToArray();
        var given = store.Request?.Records ?? [];
        try
        {
            var found = await Task.Run(() => reader.ReadAsync(evidence, loaded.Concat(given), session.Workspace.Sources, cancellationToken), cancellationToken);
            if (found.Entries.Count == 0)
            {
                return string.Join(" ", found.Problems);
            }

            results.Load(found.Entries, ResultAccuracy.Partial, $"These are examples of a finding, not all affected records.{(found.Missing > 0 ? $" {found.Missing:N0} more were not found again. {string.Join(" ", found.Problems)}" : string.Empty)}");
            navigation.NavigateTo<LogExplorerViewModel>().ShowLoaded($"{CountedConverter.Of(found.Entries.Count, "record")} of: {title}");
            if (evidence.Count == 1)
            {
                navigation.NavigateTo<LogExplorerViewModel>().SelectRecord(found.Entries[0].SourceId, found.Entries[0].RecordId);
            }

            return null;
        }
        catch (OperationCanceledException)
        {
            return "Cancelled.";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Reading the records of a finding failed");
            return "The records could not be read. Details are in the diagnostic log.";
        }
    }

    public async Task AddNoteAsync(string text)
    {
        var now = DateTimeOffset.UtcNow;
        await session.SaveNoteAsync(new InvestigationNote { Id = Guid.NewGuid().ToString("N"), CreatedAt = now, UpdatedAt = now, Text = text });
    }

    /// <summary>Everything that leaves the page through the clipboard is masked, whatever the setting for the screen is.</summary>
    public void Copy(string text) => UiDispatcher.Copy(masker.AlwaysOn().Apply(text));
}

public sealed record RuleSettingText(string Name, string Value, string Help, bool IsChanged);

public sealed record RelatedRule(string RuleId, string Text);

/// <summary>Everything about one rule and what it found: what, why, where, how much, evidence, advice and settings.</summary>
public sealed partial class FindingDetailViewModel : ObservableObject
{
    private readonly FindingActions _actions;

    public FindingDetailViewModel(QualityRuleRow row, FindingActions actions)
    {
        Row = row;
        _actions = actions;
        var (store, outcome) = (actions.Store, row.Outcome);
        Rule = store.Rules.GetValueOrDefault(outcome.RuleId);
        Services = QualityBars.Affected(outcome.Services, n => n);
        Sources = QualityBars.Affected(outcome.Sources, SourceNameConverter.NameOf);
        Notes = outcome.Notes.Select(n => new BarItem(n.Note, n.Count, n.Count.ToString("N0"))).ToList();
        Settings = SettingsOf(outcome.RuleId);
        Related = (Rule?.Related ?? []).Select(id => store.Analysis?.Rules.FirstOrDefault(r => r.RuleId == id)).OfType<RuleOutcome>()
            .Select(r => new RelatedRule(r.RuleId, $"{r.RuleId}  {r.Title}: {QualityNames.Of(r.Status).ToLowerInvariant()}")).ToList();
        Examples = Rule?.Topic is { } topic ? QualityExamples.For(topic, store.Analysis?.Frameworks ?? []) : [];
        selectedExample = Examples.FirstOrDefault(e => e.Framework == store.FrameworkInUse) ?? Examples.FirstOrDefault();
        selectedEvidence = null;
    }

    public QualityRuleRow Row { get; }

    public RuleOutcome Outcome => Row.Outcome;

    /// <summary>Null when the rule of a saved result no longer exists.</summary>
    public QualityRuleInfo? Rule { get; }

    public StatusKind Kind => Row.Kind;

    public string Heading => $"{Row.RuleId} · {Row.Status}{(Outcome.IsFinding ? $" · {Row.Severity}" : string.Empty)}";

    public string AffectedText => Outcome.Applicable == 0 || Outcome.Status is not (RuleStatus.Finding or RuleStatus.Passed)
        ? Outcome.Reason ?? "The rule counted nothing."
        : $"{QualityFormat.Count(Row.Affected, Outcome.IsEstimated)} of {Row.Applicable:N0} applicable {Outcome.Unit} ({Row.ShareText}){(Outcome.IsEstimated ? ". Estimated from a sample" : string.Empty)}. Confidence: {Outcome.Confidence.ToString().ToLowerInvariant()}.";

    public string ScoreText => Outcome.Score is { } score
        ? $"The rule reaches {QualityFormat.Score(score)} of 100 points. {(Outcome.PointsLost > 0 ? $"It costs {QualityFormat.Points(Outcome.PointsLost)} points of the overall score." : "It costs no points.")}"
        : Outcome.NotScoredReason ?? "The rule does not count in the score.";

    public string? HeuristicText => Outcome.IsHeuristic ? "This rule interprets the records, so it can be wrong in single cases. Look at the examples before you change something." : null;

    public IReadOnlyList<BarItem> Services { get; }

    public IReadOnlyList<BarItem> Sources { get; }

    public IReadOnlyList<BarItem> Notes { get; }

    public IReadOnlyList<RuleSettingText> Settings { get; }

    public IReadOnlyList<RelatedRule> Related { get; }

    public IReadOnlyList<CodeExample> Examples { get; }

    public string Disclaimer => QualityExamples.Disclaimer;

    /// <summary>A saved result keeps the references but not the texts.</summary>
    public string EvidenceNote => Outcome.Evidence.Count == 0 ? "This rule judges the logs as a whole, so there is no single record to show."
        : Outcome.Evidence.All(e => e.Text.Length == 0) ? "A saved result holds no texts. Open the original records to see them."
        : $"{CountedConverter.Of(Outcome.Evidence.Count, "example")}. Confidential values are masked.";

    public string ReferenceText => Rule?.Reference is not { } reference ? "A recommendation of Log Detective, not a requirement of a standard."
        : reference.IsRequirement ? "Required by " + reference.Name : "Builds on advice of " + reference.Name;

    public bool HasReference => Rule?.Reference is not null;

    [ObservableProperty] private CodeExample? selectedExample;
    [ObservableProperty] private QualityEvidence? selectedEvidence;
    [ObservableProperty] private string? message;

    partial void OnSelectedExampleChanged(CodeExample? value)
    {
        if (value is not null)
        {
            _actions.Store.Framework = value.Framework;
        }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task OpenRecordsAsync(CancellationToken cancellationToken)
    {
        if (Outcome.Evidence.Count > 0)
        {
            Message = "Looking for the original records…";
            Message = await _actions.OpenAsync(Row.Title, Outcome.Evidence, cancellationToken);
        }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task OpenRecordAsync(QualityEvidence? evidence, CancellationToken cancellationToken)
    {
        if ((evidence ?? SelectedEvidence) is { } one)
        {
            Message = "Looking for the original record…";
            Message = await _actions.OpenAsync(Row.Title, [one], cancellationToken);
        }
    }

    [RelayCommand] private void CopyEvidence() => _actions.Copy(SelectedEvidence is { } e ? e.Text : string.Join(Environment.NewLine, Outcome.Evidence.Select(x => x.Text)));

    [RelayCommand] private void CopyExample() => _actions.Copy(SelectedExample is { } e ? $"// {Disclaimer}{Environment.NewLine}{e.After}" : string.Empty);

    [RelayCommand]
    private async Task AddToNotesAsync()
    {
        await _actions.AddNoteAsync(string.Join(Environment.NewLine, new[] { $"Log quality {Row.RuleId}: {Row.Title}", AffectedText, Outcome.Observation, Rule is null ? null : "Recommendation: " + Rule.Recommendation }.Where(t => !string.IsNullOrEmpty(t))));
        Message = "Added to the investigation notes.";
    }

    [RelayCommand] private void OpenRelated(RelatedRule? rule) => _actions.Store.Open(QualitySection.Findings, new FindingFilter(RuleId: rule?.RuleId));

    [RelayCommand] private void OpenSettings() => _actions.Store.Open(QualitySection.Profiles, Row.RuleId);

    /// <summary>Opens the public document in the browser. The addresses are part of the rules, never of the logs.</summary>
    [RelayCommand]
    private void OpenReference()
    {
        // A plugin can bring its own reference, so only web addresses are opened.
        if (Rule?.Reference is not { } reference || !Uri.TryCreate(reference.Url, UriKind.Absolute, out var address) || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp))
        {
            return;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Message = $"No browser could be opened. The address is {reference.Url}";
        }
    }

    private List<RuleSettingText> SettingsOf(string ruleId)
    {
        if (Rule is not { } rule)
        {
            return [];
        }

        var settings = _actions.Store.Profile.SettingsOf(ruleId);
        var list = rule.AllSettings.Select(s =>
        {
            var own = settings?.Values.GetValueOrDefault(s.Key);
            return new RuleSettingText(s.Name, (string.IsNullOrEmpty(own) ? s.Default : own) + (s.Unit is { } unit ? " " + unit : string.Empty), s.Help, !string.IsNullOrEmpty(own) && own != s.Default);
        }).ToList();
        list.Insert(0, new RuleSettingText("Weight in its category", (settings?.Weight ?? rule.Weight).ToString("0.##"), "Share of the rule in the score of its category", settings?.Weight is { } w && w != rule.Weight));
        return list;
    }
}
