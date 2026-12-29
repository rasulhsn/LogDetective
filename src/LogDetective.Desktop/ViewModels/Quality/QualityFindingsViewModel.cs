using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Quality;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Quality;

namespace LogDetective.Desktop.ViewModels.Quality;

/// <summary>A value of a filter. A null value lets everything pass.</summary>
public sealed record FilterOption<T>(string Name, T? Value)
    where T : struct
{
    public override string ToString() => Name;
}

/// <summary>All rules with their results, and the details of one of them.</summary>
public sealed partial class QualityFindingsViewModel : QualitySectionViewModel
{
    private const string AnyService = "All services";

    private readonly FindingActions _actions;
    private readonly Debounce _typing = new(TimeSpan.FromMilliseconds(200));
    private bool _isLoading;

    public QualityFindingsViewModel(QualityStore store, FindingActions actions) : base(store)
    {
        _actions = actions;
        severity = Severities[0];
        category = Categories[0];
        status = Statuses[0];
    }

    public override QualitySection Section => QualitySection.Findings;

    public override string Title => "Findings";

    public override string Icon => Icons.Warning;

    public override string Hint => "Every rule with its result, evidence and advice";

    public IReadOnlyList<FilterOption<QualitySeverity>> Severities { get; } =
        [new("All severities", null), .. Enum.GetValues<QualitySeverity>().Reverse().Select(s => new FilterOption<QualitySeverity>(s.ToString(), s))];

    public IReadOnlyList<FilterOption<QualityCategory>> Categories { get; } =
        [new("All categories", null), .. Enum.GetValues<QualityCategory>().Select(c => new FilterOption<QualityCategory>(QualityNames.Of(c), c))];

    public IReadOnlyList<FilterOption<RuleStatus>> Statuses { get; } =
    [
        .. new[] { RuleStatus.Finding, RuleStatus.Passed, RuleStatus.Unavailable, RuleStatus.NotApplicable, RuleStatus.Disabled, RuleStatus.Failed }.Select(s => new FilterOption<RuleStatus>(QualityNames.Of(s), s)),
        new("All rules", null),
    ];

    [ObservableProperty] private IReadOnlyList<string> services = [AnyService];

    [ObservableProperty] private string text = string.Empty;
    [ObservableProperty] private FilterOption<QualitySeverity>? severity;
    [ObservableProperty] private FilterOption<QualityCategory>? category;
    [ObservableProperty] private FilterOption<RuleStatus>? status;
    [ObservableProperty] private string? service = AnyService;

    public BatchObservableCollection<QualityRuleRow> Rows { get; } = [];

    [ObservableProperty] private QualityRuleRow? selected;
    [ObservableProperty] private FindingDetailViewModel? detail;
    [ObservableProperty] private string summary = string.Empty;

    /// <summary>True when the logs have no finding at all, which differs from a filter that hides them.</summary>
    [ObservableProperty] private bool hasNoFindings;

    [ObservableProperty] private bool hasNoMatch;

    protected override void Show(QualityAnalysis analysis)
    {
        var service = Service;
        _isLoading = true;
        Services = [AnyService, .. analysis.Services.Select(s => s.Service)];
        Service = service is not null && Services.Contains(service) ? service : AnyService;
        _isLoading = false;
        Filter();
    }

    protected override void Open(object target)
    {
        var filter = target switch
        {
            FindingFilter f => f,
            RuleStatus => new FindingFilter(OnlyFindings: false),
            _ => new FindingFilter(),
        };
        _isLoading = true;
        Text = string.Empty;
        Severity = Severities.First(s => s.Value == filter.Severity);
        Category = Categories.First(c => c.Value == filter.Category);
        Service = Services.FirstOrDefault(s => s.Equals(filter.Service, StringComparison.OrdinalIgnoreCase)) ?? AnyService;
        Status = Statuses.First(s => s.Value == (target is RuleStatus wanted ? wanted : filter.OnlyFindings ? RuleStatus.Finding : (RuleStatus?)null));
        if (filter.RuleId is { } id && Store.Analysis?.Rules.FirstOrDefault(r => r.RuleId == id) is { } rule)
        {
            Status = rule.IsFinding ? Statuses[0] : Statuses[^1];
        }

        _isLoading = false;
        Filter(filter.RuleId);
    }

    partial void OnTextChanged(string value)
    {
        if (!_isLoading)
        {
            _typing.Run(() => Filter());
        }
    }

    partial void OnSeverityChanged(FilterOption<QualitySeverity>? value) => FilterUnlessLoading();

    partial void OnCategoryChanged(FilterOption<QualityCategory>? value) => FilterUnlessLoading();

    partial void OnStatusChanged(FilterOption<RuleStatus>? value) => FilterUnlessLoading();

    partial void OnServiceChanged(string? value) => FilterUnlessLoading();

    partial void OnSelectedChanged(QualityRuleRow? value)
    {
        // A preview brings new rows for the same rules; the details follow, without losing the selection.
        Detail = value is null ? null : new FindingDetailViewModel(value, _actions);
    }

    private void FilterUnlessLoading()
    {
        if (!_isLoading)
        {
            Filter();
        }
    }

    private void Filter(string? ruleId = null)
    {
        if (Store.Analysis is not { } analysis)
        {
            return;
        }

        var wanted = ruleId ?? Selected?.RuleId;
        var service = Service is null or AnyService ? null : Service;
        var rows = analysis.Rules
            .Where(r => (Status?.Value is not { } s || r.Status == s) && (Severity?.Value is not { } v || r.Severity == v) && (Category?.Value is not { } c || r.Category == c))
            .Where(r => service is null || r.Services.Any(x => x.Name.Equals(service, StringComparison.OrdinalIgnoreCase) && (!r.IsFinding || x.Affected > 0)))
            .Where(r => Text.Trim() is not { Length: > 0 } t || r.Title.Contains(t, StringComparison.OrdinalIgnoreCase) || r.RuleId.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                        r.Observation?.Contains(t, StringComparison.OrdinalIgnoreCase) == true)
            .OrderBy(r => r.Status).ThenByDescending(r => r.Severity).ThenByDescending(r => r.PointsLost).ThenBy(r => r.RuleId, StringComparer.Ordinal)
            .Select(r => new QualityRuleRow(r, service)).ToList();
        Rows.ReplaceWith(rows);
        Selected = rows.Find(r => r.RuleId == wanted) ?? rows.FirstOrDefault();
        var findings = analysis.Findings.Count();
        HasNoFindings = rows.Count == 0 && findings == 0 && Status?.Value == RuleStatus.Finding;
        HasNoMatch = rows.Count == 0 && !HasNoFindings;
        Summary = $"{rows.Count:N0} of {CountedConverter.Of(analysis.Rules.Count, "rule")}";
    }

    [RelayCommand] private void ClearFilter() => Open(new FindingFilter());
}
