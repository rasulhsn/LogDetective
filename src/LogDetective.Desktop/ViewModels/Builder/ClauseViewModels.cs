using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Syntax;

namespace LogDetective.Desktop.ViewModels.Builder;

/// <summary>One step of the query in the visual builder. It is an editable form of a clause of the syntax tree.</summary>
public abstract class ClauseViewModel(string title) : EditNode
{
    public string Title { get; } = title;

    public string Description { get; } = ClauseTable.All.First(c => string.Join(' ', c.Keywords) == title).Description;

    /// <exception cref="FormatException">A value is not valid.</exception>
    public abstract LdqlClause ToClause();

    public static ClauseViewModel From(LdqlClause clause) => clause switch
    {
        LastClause c => new LastClauseViewModel { Duration = DurationText.Format(c.Duration) },
        SinceClause c => new SinceClauseViewModel { From = c.From, Until = c.Until ?? string.Empty },
        ExtractClause c => new ExtractClauseViewModel { Name = c.Name, Field = Printer.Print(c.Field), Method = c.Method, Pattern = c.Pattern },
        LetClause c => new ItemsClauseViewModel("LET", c.Items.Select(ItemViewModel.From)),
        WhereClause c => new WhereClauseViewModel(c.Condition),
        CorrelateClause c => new CorrelateClauseViewModel { Fields = Print(c.Fields), Within = Print(c.Within) },
        SequenceClause c => new SequenceClauseViewModel(c),
        GroupClause c => new ItemsClauseViewModel("GROUP BY", c.Keys.Select(ItemViewModel.From), c.Aggregates.Select(ItemViewModel.From)),
        SelectClause c => new ItemsClauseViewModel("SELECT", c.Items.Select(ItemViewModel.From)),
        OrderClause c => new ItemsClauseViewModel("ORDER BY", c.Items.Select(i => new ItemViewModel { Expression = Printer.Print(i.Expression), Descending = i.Descending })),
        LimitClause c => new LimitClauseViewModel { Count = c.Count },
        _ => throw new NotSupportedException(clause.GetType().Name),
    };

    internal static string Print(IReadOnlyList<FieldExpression> fields) => string.Join(", ", fields.Select(f => Printer.Print(f)));

    internal static string Print(TimeSpan? duration) => duration is { } d ? DurationText.Format(d) : string.Empty;

    internal static LdqlExpression ParseExpression(string text)
    {
        var (expression, diagnostics) = Parser.ParseExpression(text ?? string.Empty);
        return expression is not null && diagnostics.All(d => d.Severity != LdqlSeverity.Error)
            ? expression
            : throw new FormatException(string.IsNullOrWhiteSpace(text) ? "Enter a field or a calculation." : $"'{text}': {diagnostics.FirstOrDefault()?.Message}");
    }

    internal static FieldExpression ParseField(string text) =>
        ParseExpression(text) as FieldExpression ?? throw new FormatException($"'{text}' is not a field name.");

    internal static IReadOnlyList<FieldExpression> ParseFields(string text) =>
        text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(ParseField).ToList() is { Count: > 0 } fields
            ? fields
            : throw new FormatException("Enter at least one field.");

    internal static string RequireName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? throw new FormatException("Enter a name for the calculated value.") : name.Trim();
}

public sealed partial class LastClauseViewModel() : ClauseViewModel("LAST")
{
    public static IReadOnlyList<string> Durations { get; } = ["15m", "1h", "24h", "7d"];

    [ObservableProperty] private string duration = "24h";

    public override LdqlClause ToClause() => new LastClause(Builder.Duration.Parse(Duration) ?? throw new FormatException("Enter a duration such as 24h."));
}

public sealed partial class SinceClauseViewModel() : ClauseViewModel("SINCE")
{
    [ObservableProperty] private string from = string.Empty;
    [ObservableProperty] private string until = string.Empty;

    public override LdqlClause ToClause() => string.IsNullOrWhiteSpace(From)
        ? throw new FormatException("Enter a start time such as 2026-12-01 08:00.")
        : new SinceClause(From.Trim(), string.IsNullOrWhiteSpace(Until) ? null : Until.Trim());
}

public sealed partial class ExtractClauseViewModel() : ClauseViewModel("EXTRACT")
{
    public static IReadOnlyList<ExtractMethod> Methods { get; } = Enum.GetValues<ExtractMethod>();

    [ObservableProperty] private string name = string.Empty;
    [ObservableProperty] private string field = "message";
    [ObservableProperty] private ExtractMethod method;
    [ObservableProperty] private string pattern = string.Empty;

    public override LdqlClause ToClause() => new ExtractClause(RequireName(Name), ParseField(Field), Method,
        string.IsNullOrEmpty(Pattern) ? throw new FormatException("Enter a pattern.") : Pattern);
}

public sealed class WhereClauseViewModel : ClauseViewModel
{
    public WhereClauseViewModel(LdqlExpression? condition) : base("WHERE") => Condition = Own(ConditionGroupViewModel.FromExpression(condition));

    public ConditionGroupViewModel Condition { get; }

    public override LdqlClause ToClause() => new WhereClause(Condition.ToExpression() ?? throw new FormatException("Add a condition or remove this step."));
}

public sealed partial class CorrelateClauseViewModel() : ClauseViewModel("CORRELATE BY")
{
    [ObservableProperty] private string fields = "correlation_id";
    [ObservableProperty] private string within = string.Empty;

    public override LdqlClause ToClause() => new CorrelateClause(ParseFields(Fields), Duration.Parse(Within));
}

public sealed partial class LimitClauseViewModel() : ClauseViewModel("LIMIT")
{
    [ObservableProperty] private int count = 100;

    public override LdqlClause ToClause() => Count > 0 ? new LimitClause(Count) : throw new FormatException("The limit must be greater than zero.");
}

/// <summary>An expression with an optional name (LET, SELECT, GROUP BY) or direction (ORDER BY).</summary>
public sealed partial class ItemViewModel : EditNode
{
    [ObservableProperty] private string expression = string.Empty;
    [ObservableProperty] private string name = string.Empty;
    [ObservableProperty] private bool descending;

    public static ItemViewModel From(NamedExpression item) => new() { Expression = Printer.Print(item.Expression), Name = item.Name ?? string.Empty };

    public NamedExpression ToNamed() => new(ClauseViewModel.ParseExpression(Expression), string.IsNullOrWhiteSpace(Name) ? null : Name.Trim());
}

public sealed partial class ItemsClauseViewModel : ClauseViewModel
{
    public ItemsClauseViewModel(string title, IEnumerable<ItemViewModel> items, IEnumerable<ItemViewModel>? aggregates = null) : base(title)
    {
        Items = new EditList<ItemViewModel>(this);
        Aggregates = new EditList<ItemViewModel>(this);
        Items.Reset(items);
        Aggregates.Reset(aggregates ?? []);
    }

    public EditList<ItemViewModel> Items { get; }

    public EditList<ItemViewModel> Aggregates { get; }

    public bool IsOrder => Title == "ORDER BY";

    public bool HasNames => !IsOrder;

    public bool IsGroup => Title == "GROUP BY";

    public override LdqlClause ToClause()
    {
        if (Items.Count == 0)
        {
            throw new FormatException("Add at least one item or remove this step.");
        }

        return Title switch
        {
            "LET" => new LetClause(Items.Select(i => i.ToNamed() with { Name = RequireName(i.Name) }).ToList()),
            "GROUP BY" => new GroupClause(Items.Select(i => i.ToNamed()).ToList(), Aggregates.Select(i => i.ToNamed()).ToList()),
            "SELECT" => new SelectClause(Items.Select(i => i.ToNamed()).ToList()),
            _ => new OrderClause(Items.Select(i => new OrderItem(ParseExpression(i.Expression), i.Descending)).ToList()),
        };
    }

    [RelayCommand] private void AddItem() => Items.Add(new ItemViewModel());

    [RelayCommand] private void AddAggregate() => Aggregates.Add(new ItemViewModel { Expression = "max(timestamp)", Name = "latest" });
}

public sealed partial class SequenceClauseViewModel : ClauseViewModel
{
    public SequenceClauseViewModel(SequenceClause clause) : base("SEQUENCE BY")
    {
        by = Print(clause.By);
        within = Print(clause.Within);
        tolerance = clause.Tolerance == TimeSpan.Zero ? string.Empty : Print(clause.Tolerance);
        overlapping = clause.Overlapping;
        strict = clause.Strict;
        find = clause.Find;
        Steps = Own(new StepListViewModel(clause.Steps));
    }

    public static IReadOnlyList<SequenceFind> Outcomes { get; } = Enum.GetValues<SequenceFind>();

    public StepListViewModel Steps { get; }

    [ObservableProperty] private string by;
    [ObservableProperty] private string within;
    [ObservableProperty] private string tolerance;
    [ObservableProperty] private bool overlapping;
    [ObservableProperty] private bool strict;
    [ObservableProperty] private SequenceFind find;

    public override LdqlClause ToClause() => new SequenceClause(ParseFields(By), Steps.ToSteps(), Find)
    {
        Within = Duration.Parse(Within), Tolerance = Duration.Parse(Tolerance) ?? TimeSpan.Zero, Overlapping = Overlapping, Strict = Strict,
    };
}
