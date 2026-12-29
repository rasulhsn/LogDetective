using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Quality;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.Converters;

namespace LogDetective.Desktop.ViewModels.Quality;

/// <param name="Rank">1 is worth the most points.</param>
public sealed record Recommendation(int Rank, QualityRuleRow Rule, string Advice, string Gain, FindingDetailViewModel Detail)
{
    public StatusKind Kind => Rule.Kind;
}

/// <summary>What to change, the most valuable first.</summary>
public sealed partial class RecommendationsViewModel : QualitySectionViewModel
{
    private readonly FindingActions _actions;

    public RecommendationsViewModel(QualityStore store, FindingActions actions) : base(store)
    {
        _actions = actions;
        framework = store.FrameworkInUse;
        store.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(QualityStore.Framework) && Framework != store.FrameworkInUse)
            {
                Framework = store.FrameworkInUse;
            }
        };
    }

    public override QualitySection Section => QualitySection.Recommendations;

    public override string Title => "Recommendations";

    public override string Icon => Icons.Bulb;

    public override string Hint => "What to change, the most valuable first";

    public IReadOnlyList<string> Frameworks => FrameworkHints.All;

    [ObservableProperty] private string framework;
    [ObservableProperty] private string frameworkNote = string.Empty;
    [ObservableProperty] private IReadOnlyList<Recommendation> items = [];
    [ObservableProperty] private Recommendation? selected;
    [ObservableProperty] private string summary = string.Empty;
    [ObservableProperty] private bool hasNothingToImprove;

    protected override void Show(QualityAnalysis analysis)
    {
        var id = Selected?.Rule.RuleId;
        Framework = Store.FrameworkInUse;
        FrameworkNote = analysis.Frameworks.Count == 0 ? "The logs do not show which library wrote them. Choose yours."
            : $"The field names point to {string.Join(" and ", analysis.Frameworks)}. Choose another library if that is wrong.";
        Items = analysis.Findings.OrderByDescending(f => f.PointsLost).ThenByDescending(f => f.Severity).ThenBy(f => f.RuleId, StringComparer.Ordinal).Select((f, i) =>
        {
            var row = new QualityRuleRow(f, null);
            return new Recommendation(i + 1, row, Store.Rules.GetValueOrDefault(f.RuleId)?.Recommendation ?? "The rule of this result no longer exists.",
                f.PointsLost > 0 ? $"up to {QualityFormat.Points(f.PointsLost)} points" : "no points", new FindingDetailViewModel(row, _actions));
        }).ToList();
        HasNothingToImprove = Items.Count == 0;
        Selected = Items.FirstOrDefault(i => i.Rule.RuleId == id) ?? Items.FirstOrDefault();
        var lost = analysis.Findings.Sum(f => f.PointsLost);
        Summary = Items.Count == 0 ? string.Empty
            : $"{CountedConverter.Of(Items.Count, "recommendation")}. Points say what a rule costs now. A change can move other rules too, so analyze again afterwards; together the findings cost {QualityFormat.Points(lost)} points.";
    }

    partial void OnFrameworkChanged(string value)
    {
        if (value is null)
        {
            return;
        }

        Store.Framework = value;
        foreach (var item in Items)
        {
            item.Detail.SelectedExample = item.Detail.Examples.FirstOrDefault(e => e.Framework == value) ?? item.Detail.SelectedExample;
        }
    }

    [RelayCommand] private void OpenFinding(Recommendation? item) => Store.Open(QualitySection.Findings, new FindingFilter(RuleId: item?.Rule.RuleId));
}
