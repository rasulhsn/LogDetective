using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.Controls.Charts;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Quality;

namespace LogDetective.Desktop.ViewModels.Quality;

/// <summary>How the score of each category comes about, rule by rule.</summary>
public sealed partial class CategoriesViewModel(QualityStore store) : QualitySectionViewModel(store)
{
    public override QualitySection Section => QualitySection.Categories;

    public override string Title => "Categories";

    public override string Icon => Icons.Chart;

    public override string Hint => "How the score is calculated, rule by rule";

    [ObservableProperty] private IReadOnlyList<BarItem> bars = [];
    [ObservableProperty] private QualityCategory selected;
    [ObservableProperty] private string name = string.Empty;
    [ObservableProperty] private string calculation = string.Empty;

    public BatchObservableCollection<QualityRuleRow> Rules { get; } = [];

    protected override void Show(QualityAnalysis analysis)
    {
        Bars = QualityBars.Categories(analysis.Score);
        ShowCategory();
    }

    protected override void Open(object target)
    {
        if (target is QualityCategory category)
        {
            Selected = category;
        }
    }

    partial void OnSelectedChanged(QualityCategory value) => ShowCategory();

    private void ShowCategory()
    {
        if (Store.Analysis is not { } analysis)
        {
            return;
        }

        Name = QualityNames.Of(Selected);
        Rules.ReplaceWith(analysis.Rules.Where(r => r.Category == Selected).OrderByDescending(r => r.PointsLost).ThenBy(r => r.Status).ThenBy(r => r.RuleId, StringComparer.Ordinal).Select(r => new QualityRuleRow(r, null)));
        Calculation = analysis.Score.Categories.FirstOrDefault(c => c.Category == Selected) is not { Score: { } score } own
            ? "This category has no score: the profile leaves it out, or none of its checks had enough records. It does not lower the overall score."
            : $"{QualityFormat.Score(score)} of 100 points is the average of {CountedConverter.Of(own.Scored, "rule")}, weighted by the numbers in the column Weight. " +
              $"The category decides {QualityFormat.Points(own.Points)} % of the overall score and costs {QualityFormat.Points(own.PointsLost)} points." +
              (own.IsLimited ? $" A critical finding limits it to {ScoringLimits.CategoryWithCritical:0} points." : string.Empty) +
              (own.Unavailable > 0 ? $" {CountedConverter.Of(own.Unavailable, "check")} could not be carried out and does not count." : string.Empty);
    }

    [RelayCommand]
    private void Select(object? key)
    {
        if (key is QualityCategory category)
        {
            Selected = category;
        }
    }

    [RelayCommand] private void OpenRule(QualityRuleRow? row) => Store.Open(QualitySection.Findings, new FindingFilter(RuleId: row?.RuleId, OnlyFindings: false));
}

/// <summary>Services and categories side by side.</summary>
public sealed partial class ServicesViewModel(QualityStore store) : QualitySectionViewModel(store)
{
    private IReadOnlyList<ServiceScore> _scores = [];

    public override QualitySection Section => QualitySection.Services;

    public override string Title => "Services";

    public override string Icon => Icons.Flow;

    public override string Hint => "Which service has which problem";

    [ObservableProperty] private IReadOnlyList<HeatRow> rows = [];
    [ObservableProperty] private IReadOnlyList<string> columns = [];
    [ObservableProperty] private HeatCell? cell;
    [ObservableProperty] private string name = string.Empty;
    [ObservableProperty] private string summary = string.Empty;
    [ObservableProperty] private string? unnamedNote;

    public BatchObservableCollection<QualityRuleRow> Findings { get; } = [];

    protected override void Show(QualityAnalysis analysis)
    {
        var selected = Cell is { } old && old.Row < _scores.Count ? _scores[old.Row].Service : null;
        _scores = analysis.Services.OrderBy(s => s.Score.Value ?? 101).ThenBy(s => s.Service, StringComparer.OrdinalIgnoreCase).ToList();
        var categories = Enum.GetValues<QualityCategory>();
        Columns = ["Overall", .. categories.Select(QualityNames.Of)];
        Rows = _scores.Select(s => new HeatRow(s.Service, [s.Score.Value, .. categories.Select(c => Of(s, c)?.Score)],
        [
            s.Score.Value is null ? s.Score.Remark ?? "Not enough data" : $"Grade {QualityNames.Of(s.Score.Grade)}, {CountedConverter.Of(s.Records, "record")}",
            .. categories.Select(c => Of(s, c) is { Score: not null } own ? CountedConverter.Of(own.Findings, "finding") : "No check of this category counts for this service"),
        ])).ToList();
        UnnamedNote = analysis.Services.Any(s => !s.IsNamed) ? "Rows without a service name stand for a source: its records do not say which service wrote them." : null;
        var row = _scores.ToList().FindIndex(s => s.Service == selected);
        Cell = _scores.Count == 0 ? null : new HeatCell(Math.Max(0, row), row < 0 ? -1 : Cell?.Column ?? -1);
        ShowCell();
    }

    protected override void Open(object target)
    {
        if (target is string service && _scores.ToList().FindIndex(s => s.Service.Equals(service, StringComparison.OrdinalIgnoreCase)) is >= 0 and var row)
        {
            Cell = new HeatCell(row, -1);
        }
    }

    partial void OnCellChanged(HeatCell? value) => ShowCell();

    private static CategoryScore? Of(ServiceScore service, QualityCategory category) => service.Score.Categories.FirstOrDefault(c => c.Category == category);

    private QualityCategory? SelectedCategory => Cell is { Column: > 0 } c ? Enum.GetValues<QualityCategory>()[c.Column - 1] : null;

    private void ShowCell()
    {
        if (Store.Analysis is not { } analysis || Cell is not { } at || at.Row >= _scores.Count)
        {
            Findings.ReplaceWith([]);
            (Name, Summary) = (string.Empty, string.Empty);
            return;
        }

        var service = _scores[at.Row];
        var category = SelectedCategory;
        Name = service.Service + (category is { } c ? $" · {QualityNames.Of(c)}" : string.Empty);
        var rows = analysis.Findings.Where(f => (category is null || f.Category == category) && f.Services.Any(s => s.Affected > 0 && s.Name.Equals(service.Service, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(f => f.Severity).ThenByDescending(f => f.PointsLost).Select(f => new QualityRuleRow(f, service.Service)).ToList();
        Findings.ReplaceWith(rows);
        Summary = $"{CountedConverter.Of(service.Records, "record")}, {(service.Score.Value is { } v ? $"{QualityFormat.Score(v)} points, grade {QualityNames.Of(service.Score.Grade)}" : "no score: " + (service.Score.Remark ?? "not enough data"))}, " +
                  $"{QualityFormat.Percent(service.Score.Coverage)} of the checks possible";
    }

    [RelayCommand]
    private void OpenCell()
    {
        if (Cell is { } at && at.Row < _scores.Count)
        {
            Store.Open(QualitySection.Findings, new FindingFilter(Service: _scores[at.Row].Service, Category: SelectedCategory));
        }
    }

    [RelayCommand]
    private void OpenFinding(QualityRuleRow? row)
    {
        if (row is not null)
        {
            Store.Open(QualitySection.Findings, new FindingFilter(Service: row.Service, RuleId: row.RuleId));
        }
    }
}

/// <summary>A field with what is shown about it.</summary>
public sealed class SchemaRow(SchemaField schema)
{
    public SchemaField Field => schema;

    public string Path => schema.Path;

    public string Role => schema.Role == Application.Quality.Records.FieldRole.None ? string.Empty : schema.Role.ToString();

    public string Presence => QualityFormat.Percent(schema.Presence);

    public string Type => schema.Types.Count == 0 ? "—" : string.Join(", ", schema.Types.OrderByDescending(t => t.Records).Select(t => t.Kind.ToString().ToLowerInvariant()));

    public string Distinct => QualityFormat.Count(schema.Distinct, schema.IsDistinctEstimated);

    public string Missing => QualityFormat.Percent(schema.NullShare + schema.EmptyShare);

    public StatusKind Kind => schema.HasConflict ? StatusKind.Warning : StatusKind.Neutral;

    public string Remark => schema.HasConflict ? "Types differ" : schema.IsExpected ? "Expected" : string.Empty;
}

/// <summary>The fields that the records really have.</summary>
public sealed partial class SchemaViewModel(QualityStore store) : QualitySectionViewModel(store)
{
    public const string AllFields = "All fields";
    private static readonly string[] Kinds = [AllFields, "With different types", "Known meaning", "Not in every service", "Expected by the profile"];

    private readonly Debounce _typing = new(TimeSpan.FromMilliseconds(200));

    public override QualitySection Section => QualitySection.Schema;

    public override string Title => "Schema Explorer";

    public override string Icon => Icons.Code;

    public override string Hint => "Fields, types, coverage and conflicts";

    public IReadOnlyList<string> Filters { get; } = Kinds;

    [ObservableProperty] private string filter = AllFields;
    [ObservableProperty] private string text = string.Empty;
    [ObservableProperty] private string summary = string.Empty;
    [ObservableProperty] private bool hasNoFields;

    /// <summary>What records should have, whatever the name of the field is.</summary>
    [ObservableProperty] private IReadOnlyList<BarItem> expected = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Types), nameof(FieldServices), nameof(Examples), nameof(Period), nameof(ExamplesNote))]
    private SchemaRow? selected;

    public BatchObservableCollection<SchemaRow> Fields { get; } = [];

    public IReadOnlyList<BarItem> Types => Selected?.Field is not { } f ? [] : f.Types.OrderByDescending(t => t.Records)
        .Select(t => new BarItem(t.Kind.ToString(), t.Records, $"{t.Records:N0} · {QualityFormat.Percent((double)t.Records / Math.Max(1, f.Types.Sum(x => x.Records)))}")).ToList();

    /// <summary>Services without the field are listed too, because that is what one looks for here.</summary>
    public IReadOnlyList<BarItem> FieldServices => Selected?.Field is not { } f || Store.Analysis is not { } analysis ? [] : analysis.Services
        .Select(s => f.Services.FirstOrDefault(x => x.Service.Equals(s.Service, StringComparison.OrdinalIgnoreCase)) ?? new FieldInService(s.Service, 0, default)).OrderBy(s => s.Presence).Take(30)
        .Select(s => new BarItem(s.Service, s.Presence * 100, s.Presence > 0 ? $"{QualityFormat.Percent(s.Presence)} · {s.Type.ToString().ToLowerInvariant()}" : "missing")).ToList();

    public IReadOnlyList<string> Examples => Selected?.Field.Examples ?? [];

    public string ExamplesNote => Selected is null ? string.Empty : Examples.Count > 0 ? "Confidential values are masked." : "No values are kept for this field.";

    public string Period => Selected?.Field is { } f ? QualityFormat.Period(f.First, f.Last) : string.Empty;

    protected override void Show(QualityAnalysis analysis)
    {
        Expected = analysis.Identifiers.Concat(analysis.Context).Where(c => c.Applicable > 0).Select(c => new BarItem(c.Name, c.Share * 100, $"{QualityFormat.Percent(c.Share)} · {c.Applicable - c.Present:N0} without")
        {
            Detail = c.Basis,
        }).ToList();
        ShowFields();
    }

    protected override void Open(object target)
    {
        if (target is string path)
        {
            (Filter, Text) = (AllFields, string.Empty);
            ShowFields();
            Selected = Fields.FirstOrDefault(f => f.Path == path) ?? Selected;
        }
    }

    partial void OnFilterChanged(string value) => ShowFields();

    partial void OnTextChanged(string value) => _typing.Run(ShowFields);

    private void ShowFields()
    {
        if (Store.Analysis is not { } analysis)
        {
            return;
        }

        var selected = Selected?.Path;
        var services = analysis.Services.Count;
        var rows = analysis.Fields.Where(f => f.Path.Contains(Text.Trim(), StringComparison.OrdinalIgnoreCase)).Where(f => Array.IndexOf(Kinds, Filter) switch
        {
            1 => f.HasConflict,
            2 => f.Role != Application.Quality.Records.FieldRole.None,
            3 => f.Services.Count(s => s.Presence > 0) < services,
            4 => f.IsExpected,
            _ => true,
        }).OrderByDescending(f => f.Records).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Select(f => new SchemaRow(f)).ToList();
        Fields.ReplaceWith(rows);
        Selected = rows.Find(r => r.Path == selected) ?? rows.FirstOrDefault();
        HasNoFields = rows.Count == 0;
        Summary = $"{rows.Count:N0} of {CountedConverter.Of(analysis.Fields.Count, "field")}, {CountedConverter.Of(analysis.Fields.Count(f => f.HasConflict), "type conflict")}";
    }
}
