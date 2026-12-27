using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Syntax;

namespace LogDetective.Desktop.ViewModels.Builder;

/// <summary>Editable form of a <see cref="SequenceStep"/>.</summary>
public abstract class StepViewModel : EditNode
{
    /// <exception cref="FormatException">A value is not valid.</exception>
    public abstract SequenceStep ToStep();

    public static StepViewModel From(SequenceStep step) => step switch
    {
        EventStep e => new EventStepViewModel(e),
        AllOfStep a => new BranchStepViewModel(true, a.Branches),
        AnyOfStep a => new BranchStepViewModel(false, a.Branches),
        _ => throw new NotSupportedException(step.GetType().Name),
    };
}

public sealed partial class EventStepViewModel : StepViewModel
{
    public EventStepViewModel() : this(new EventStep(new BinaryExpression("CONTAINS", new FieldExpression(FieldPath.Parse("message")), new LiteralExpression(string.Empty))))
    {
    }

    public EventStepViewModel(EventStep step)
    {
        Condition = Own(ConditionGroupViewModel.FromExpression(step.Condition));
        name = step.Name ?? string.Empty;
        presence = step.Presence;
        minCount = step.MinCount;
        maxCount = step.MaxCount;
        within = step.Within is { } w ? DurationText.Format(w) : string.Empty;
    }

    public static IReadOnlyList<StepPresence> Presences { get; } = Enum.GetValues<StepPresence>();

    public ConditionGroupViewModel Condition { get; }

    [ObservableProperty] private string name;
    [ObservableProperty] private StepPresence presence;
    [ObservableProperty] private int minCount;
    [ObservableProperty] private int maxCount;
    [ObservableProperty] private string within;

    public override SequenceStep ToStep()
    {
        var condition = Condition.ToExpression() ?? throw new FormatException("An event has no condition.");
        if (condition is BinaryExpression { Operator: "CONTAINS", Right: LiteralExpression { Value: "" } })
        {
            throw new FormatException("Enter the text that identifies the event.");
        }

        if (MinCount < 1 || MaxCount < MinCount)
        {
            throw new FormatException("The expected count must be at least 1, and the largest count not smaller than the smallest.");
        }

        return new EventStep(condition)
        {
            Name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim(), Presence = Presence, MinCount = MinCount, MaxCount = MaxCount, Within = Duration.Parse(Within),
        };
    }

    // Keeps the range valid while the user edits one end.
    partial void OnMinCountChanged(int value)
    {
        if (MaxCount < value)
        {
            MaxCount = value;
        }
    }
}

/// <summary>Parallel (ALL OF) or alternative (ANY OF) branches.</summary>
public sealed partial class BranchStepViewModel : StepViewModel
{
    public BranchStepViewModel(bool requiresAll, IEnumerable<IReadOnlyList<SequenceStep>> branches)
    {
        Branches = new EditList<StepListViewModel>(this);
        this.requiresAll = requiresAll;
        Branches.Reset(branches.Select(b => new StepListViewModel(b)));
    }

    public static IReadOnlyList<OptionItem> Modes { get; } = [new("True", "All branches, in any order"), new("False", "One of the branches")];

    public EditList<StepListViewModel> Branches { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Mode))]
    private bool requiresAll;

    public string Mode
    {
        get => RequiresAll.ToString();
        set => RequiresAll = value == bool.TrueString;
    }

    public override SequenceStep ToStep()
    {
        var branches = Branches.Select(b => b.ToSteps()).ToList();
        if (branches.Count < 2)
        {
            throw new FormatException("Branches need at least two alternatives.");
        }

        return RequiresAll ? new AllOfStep(branches) : new AnyOfStep(branches);
    }

    [RelayCommand] private void AddBranch() => Branches.Add(new StepListViewModel([], addEvent: true));
}

/// <summary>Steps that follow each other.</summary>
public sealed partial class StepListViewModel : EditNode
{
    public StepListViewModel(IEnumerable<SequenceStep> steps, bool addEvent = false)
    {
        Steps = new EditList<StepViewModel>(this);
        Steps.Reset(steps.Select(StepViewModel.From));
        if (addEvent)
        {
            Steps.Add(new EventStepViewModel());
        }
    }

    public EditList<StepViewModel> Steps { get; }

    /// <exception cref="FormatException">A step is not valid. The step shows the reason.</exception>
    public IReadOnlyList<SequenceStep> ToSteps()
    {
        var result = new List<SequenceStep>();
        FormatException? failure = null;
        foreach (var step in Steps)
        {
            try
            {
                result.Add(step.ToStep());
                step.Error = null;
            }
            catch (FormatException ex)
            {
                step.Error = ex.Message;
                failure ??= ex;
            }
        }

        return failure is not null ? throw failure : result.Count > 0 ? result : throw new FormatException("Add at least one event.");
    }

    [RelayCommand] private void AddEvent() => Steps.Add(new EventStepViewModel());

    [RelayCommand] private void AddParallel() => Steps.Add(NewBranch(true));

    [RelayCommand] private void AddAlternatives() => Steps.Add(NewBranch(false));

    private static BranchStepViewModel NewBranch(bool all)
    {
        var step = new BranchStepViewModel(all, []);
        step.Branches.Add(new StepListViewModel([], addEvent: true));
        step.Branches.Add(new StepListViewModel([], addEvent: true));
        return step;
    }
}

internal static class Duration
{
    /// <summary>Null for an empty box.</summary>
    public static TimeSpan? Parse(string? text) => string.IsNullOrWhiteSpace(text)
        ? null
        : DurationText.TryParse(text, out var value) ? value : throw new FormatException($"'{text}' is not a duration. Use a form such as 30s, 5m or 2h.");
}
