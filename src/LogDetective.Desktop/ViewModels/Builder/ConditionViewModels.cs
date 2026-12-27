using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Building;
using LogDetective.Application.Ldql.Syntax;

namespace LogDetective.Desktop.ViewModels.Builder;

/// <summary>Editable form of a <see cref="ConditionNode"/>.</summary>
public abstract class ConditionViewModel : EditNode
{
    public abstract ConditionNode ToNode();

    public static ConditionViewModel From(ConditionNode node) => node switch
    {
        ConditionGroup g => new ConditionGroupViewModel(g),
        ConditionRow r => new ConditionRowViewModel { Field = r.Field, Operator = r.Operator, Value = r.Value },
        ConditionText t => new ConditionTextViewModel { Expression = t.Expression },
        _ => throw new NotSupportedException(node.GetType().Name),
    };
}

public sealed partial class ConditionRowViewModel : ConditionViewModel
{
    public static IReadOnlyList<string> Operators => ConditionModel.Operators;

    public static IReadOnlyList<string> Fields { get; } = FieldResolver.KnownFields.Select(f => f.Name).ToList();

    [ObservableProperty] private string field = "message";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsValue))]
    private string @operator = "CONTAINS";

    [ObservableProperty] private string value = string.Empty;

    public bool NeedsValue => ConditionModel.NeedsValue(Operator);

    public override ConditionNode ToNode() => new ConditionRow(Field ?? string.Empty, Operator, Value ?? string.Empty);
}

public sealed partial class ConditionTextViewModel : ConditionViewModel
{
    [ObservableProperty] private string expression = string.Empty;

    public override ConditionNode ToNode() => new ConditionText(Expression);
}

public sealed partial class ConditionGroupViewModel : ConditionViewModel
{
    public ConditionGroupViewModel() => Items = new EditList<ConditionViewModel>(this);

    public ConditionGroupViewModel(ConditionGroup group) : this()
    {
        matchAll = group.MatchAll;
        Items.Reset(group.Items.Select(From));
    }

    public static IReadOnlyList<OptionItem> Modes { get; } = [new("True", "All of these"), new("False", "Any of these")];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Mode))]
    private bool matchAll = true;

    public string Mode
    {
        get => MatchAll.ToString();
        set => MatchAll = value == bool.TrueString;
    }

    public EditList<ConditionViewModel> Items { get; }

    /// <summary>A group for any condition: a single row becomes a group with one row.</summary>
    public static ConditionGroupViewModel FromExpression(LdqlExpression? expression) => expression is null
        ? new ConditionGroupViewModel()
        : new ConditionGroupViewModel(ConditionModel.FromExpression(expression) is ConditionGroup g ? g : new ConditionGroup(true, [ConditionModel.FromExpression(expression)]));

    public override ConditionNode ToNode() => new ConditionGroup(MatchAll, Items.Select(i => i.ToNode()).ToList());

    /// <exception cref="FormatException">A row is not valid.</exception>
    public LdqlExpression? ToExpression() => ConditionModel.ToExpression(ToNode());

    [RelayCommand] private void AddRow() => Items.Add(new ConditionRowViewModel());

    [RelayCommand] private void AddGroup() => Items.Add(new ConditionGroupViewModel(new ConditionGroup(!MatchAll, [new ConditionRow("message", "CONTAINS", string.Empty)])));

    [RelayCommand] private void AddText() => Items.Add(new ConditionTextViewModel());
}
