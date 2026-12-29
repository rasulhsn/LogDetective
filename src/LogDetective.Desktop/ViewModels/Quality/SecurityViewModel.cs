using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Quality;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.Converters;
using LogDetective.Domain.Quality;

namespace LogDetective.Desktop.ViewModels.Quality;

/// <summary>One kind of confidential value and whether it was found.</summary>
public sealed class SensitiveKindRow(RuleOutcome outcome, string group)
{
    /// <summary>Heading above the kinds that belong together.</summary>
    public string Group => group;

    public QualityRuleRow Rule { get; } = new(outcome, null);

    public string Name { get; } = outcome.Title.Replace(" in the logs", string.Empty, StringComparison.Ordinal);

    public StatusKind Kind => QualityFormat.KindOf(outcome);

    public string State => outcome.Status switch
    {
        RuleStatus.Finding => $"Found in {CountedConverter.Of(outcome.Affected, "record")}",
        RuleStatus.Passed => outcome.Affected > 0 ? $"In {CountedConverter.Of(outcome.Affected, "record")}, tolerated by the profile" : "Nothing found",
        _ => QualityNames.Of(outcome.Status),
    };

    /// <summary>Where the values are: names of fields, never the values.</summary>
    public string Places => outcome.Affected == 0 ? outcome.Reason ?? string.Empty : string.Join(", ", outcome.Notes.Take(4).Select(n => $"{n.Note} ({n.Count:N0})")) + (outcome.Notes.Count > 4 ? $" and {outcome.Notes.Count - 4} more" : string.Empty);

    public string Services => Rule.Service;
}

/// <summary>Credentials and personal information, kept apart because they call for different reactions.</summary>
public sealed partial class SecurityViewModel(QualityStore store, FindingActions actions) : QualitySectionViewModel(store)
{
    private const string CredentialRules = "SEC-";

    public override QualitySection Section => QualitySection.Security;

    public override string Title => "Security & Privacy";

    public override string Icon => Icons.Shield;

    public override string Hint => "Credentials and personal information in the logs";

    public string Notice => "Values are recognised by their form and by the names of fields. Some are missed and some are harmless. Nothing was tried out or sent anywhere, and this is no proof of compliance with a law or a standard.";

    /// <summary>Credentials first, then personal information.</summary>
    [ObservableProperty] private IReadOnlyList<SensitiveKindRow> kinds = [];

    /// <summary>Set when masking hides the values from the analysis.</summary>
    [ObservableProperty] private string? unavailable;

    [ObservableProperty] private SensitiveKindRow? selected;
    [ObservableProperty] private FindingDetailViewModel? detail;

    protected override void Show(QualityAnalysis analysis)
    {
        var id = Selected?.Rule.RuleId;
        var rules = analysis.Rules.Where(r => r.Category == QualityCategory.Security && r.Status != RuleStatus.Disabled)
            .OrderBy(r => r.Status).ThenByDescending(r => r.Severity).ThenByDescending(r => r.Affected).ThenBy(r => r.RuleId, StringComparer.Ordinal).ToLookup(IsCredential);
        var rows = Group("Credentials and secrets", rules[true]).Concat(Group("Personal information", rules[false])).ToList();
        Unavailable = rows.Find(r => r.Rule.Outcome.Status == RuleStatus.Unavailable)?.Rule.Outcome.Reason;
        Kinds = rows;
        Selected = rows.Find(r => r.Rule.RuleId == id) ?? rows.Find(r => r.Rule.Outcome.IsFinding) ?? rows.FirstOrDefault();
    }

    private static bool IsCredential(RuleOutcome rule) => rule.RuleId.StartsWith(CredentialRules, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<SensitiveKindRow> Group(string name, IEnumerable<RuleOutcome> outcomes)
    {
        var rules = outcomes.ToList();
        var found = rules.Count(r => r.IsFinding);
        var state = found > 0 ? $"{found} of {CountedConverter.Of(rules.Count, "kind")} found" : rules.TrueForAll(r => r.Status == RuleStatus.Unavailable) ? "could not be checked" : "nothing found";
        return rules.Select(r => new SensitiveKindRow(r, $"{name}: {state}"));
    }

    partial void OnSelectedChanged(SensitiveKindRow? value) => Detail = value is null ? null : new FindingDetailViewModel(value.Rule, actions);

    [RelayCommand] private void OpenFinding() => Store.Open(QualitySection.Findings, new FindingFilter(RuleId: Selected?.Rule.RuleId));
}
