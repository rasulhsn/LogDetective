using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Definitions;
using LogDetective.Application.Fields;
using LogDetective.Application.Relationships;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels.Builder;
using LogDetective.Domain.Relationships;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Desktop.ViewModels.Definitions;

public sealed class CorrelationRulesViewModel : DefinitionListViewModel<CorrelationRule, CorrelationRuleItem>
{
    private readonly DefinitionValidator _validator;
    private readonly RelationshipEngine _engine;
    private readonly ResultsStore _results;

    public CorrelationRulesViewModel(WorkspaceSession session, IDialogService dialogs, DefinitionValidator validator, RelationshipEngine engine, ResultsStore results) : base(session, dialogs)
    {
        _validator = validator;
        _engine = engine;
        _results = results;
        Settings = new RelationshipSettingsViewModel(session);
    }

    public override string Title => "Correlation rules";

    public override string Help => "State when records belong together. Identifiers of one operation give confirmed relationships; all other shared values only inferred ones.";

    public override object Settings { get; }

    protected override string Kind => "correlation-rules";

    protected override IReadOnlyList<CorrelationRule> Read(Workspace workspace) => workspace.CorrelationRules;

    protected override Workspace Write(Workspace workspace, IReadOnlyList<CorrelationRule> items) => workspace with { CorrelationRules = items };

    protected override string IdOf(CorrelationRule item) => item.Id;

    protected override CorrelationRule CreateNew(string id) => new() { Id = id, Name = "Order", Parts = [new([new("order_id")])] };

    protected override CorrelationRule Copy(CorrelationRule item, string id, string? name = null) => item with { Id = id, Name = name ?? item.Name };

    protected override CorrelationRuleItem Edit(CorrelationRule item) => new(item, TryRuleAsync);

    protected override IReadOnlyList<string> Validate(CorrelationRule item) => _validator.Validate(item);

    private async Task<string> TryRuleAsync(CorrelationRule rule)
    {
        if (_validator.Validate(rule) is { Count: > 0 } problems)
        {
            return problems[0];
        }

        if (_results.Entries.Count == 0)
        {
            return "Run a search in the Log Explorer first. The rule is tried on its records.";
        }

        // Tried as an identifier, because only that groups records; the answer shows how selective the value is.
        var entries = _results.Entries.ToArray();
        var names = Session.Workspace.Sources.ToDictionary(s => s.Id, s => s.Name);
        var result = await Task.Run(() => _engine.Analyze(entries, [rule with { IsEnabled = true, IsUniqueIdentifier = true }], new(), names, CancellationToken.None));
        var groups = result.Transactions.Where(t => t.Confirmed.Count > 1).ToList();
        return $"{entries.Length - result.Unrelated:N0} of {entries.Length:N0} records have the value. {groups.Count:N0} groups of 2 or more records" +
               (groups.Count == 0 ? "." : $", the largest with {groups.Max(g => g.Confirmed.Count):N0}. {groups.Count(g => g.Services.Count > 1):N0} groups span several services.");
    }
}

public sealed partial class RuleFieldViewModel : EditNode
{
    [ObservableProperty] private string expression = string.Empty;
    [ObservableProperty] private string origin = string.Empty;

    internal static RuleFieldViewModel From(CorrelationField field) => new() { Expression = field.Expression, Origin = field.Origin ?? string.Empty };

    internal CorrelationField ToField() => new(Expression.Trim(), string.IsNullOrWhiteSpace(Origin) ? null : Origin.Trim());
}

/// <summary>One value that must be equal, with the fields that can hold it.</summary>
public sealed partial class RulePartViewModel : EditNode
{
    public RulePartViewModel(CorrelationKeyPart part)
    {
        Fields = new EditList<RuleFieldViewModel>(this);
        Targets = new EditList<RuleFieldViewModel>(this);
        Fields.Reset(part.Fields.Select(RuleFieldViewModel.From));
        Targets.Reset(part.TargetFields.Select(RuleFieldViewModel.From));
    }

    public EditList<RuleFieldViewModel> Fields { get; }

    public EditList<RuleFieldViewModel> Targets { get; }

    [RelayCommand] private void AddField() => Fields.Add(new RuleFieldViewModel());

    [RelayCommand] private void AddTarget() => Targets.Add(new RuleFieldViewModel());

    internal CorrelationKeyPart ToPart(bool isDirected) => new(Fields.Select(f => f.ToField()).ToList()) { TargetFields = isDirected ? Targets.Select(f => f.ToField()).ToList() : [] };
}

public sealed partial class CorrelationRuleItem : DefinitionItem<CorrelationRule>
{
    private readonly Func<CorrelationRule, Task<string>> _try;

    public CorrelationRuleItem(CorrelationRule rule, Func<CorrelationRule, Task<string>> tryRule) : base(rule.Id, rule.Name, rule.Description, rule.IsEnabled)
    {
        _try = tryRule;
        Parts = new EditList<RulePartViewModel>(this);
        Parts.Reset(rule.Parts.Select(p => new RulePartViewModel(p)));
        isUniqueIdentifier = rule.IsUniqueIdentifier;
        isDirected = rule.IsDirected;
        weight = rule.Weight;
        window = rule.Window is { } w ? DurationText.Format(w) : string.Empty;
    }

    public override string Summary => IsUniqueIdentifier ? "Confirms relationships" : $"Suggests relationships, strength {Weight:0.##}";

    public EditList<RulePartViewModel> Parts { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private bool isUniqueIdentifier;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private double weight;

    [ObservableProperty] private bool isDirected;
    [ObservableProperty] private string window;
    [ObservableProperty] private string? tryResult;

    protected override bool IsEdit(string? propertyName) => base.IsEdit(propertyName) && propertyName is not nameof(TryResult);

    [RelayCommand] private void AddPart() => Parts.Add(new RulePartViewModel(new([new(string.Empty)])));

    [RelayCommand]
    private async Task TryAsync()
    {
        try
        {
            TryResult = await _try(ToDefinition());
        }
        catch (FormatException ex)
        {
            TryResult = ex.Message;
        }
    }

    public override CorrelationRule ToDefinition() => new()
    {
        Id = Id, Name = Name.Trim(), Description = DescriptionOrNull, IsEnabled = IsEnabled, IsUniqueIdentifier = IsUniqueIdentifier, Weight = Weight,
        Window = Duration.Parse(Window), Parts = Parts.Select(p => p.ToPart(IsDirected)).ToList(),
    };
}

public sealed partial class ClockCorrectionViewModel : EditNode
{
    [ObservableProperty] private string origin = string.Empty;

    /// <summary>In milliseconds; negative when the clock is ahead.</summary>
    [ObservableProperty] private double milliseconds;
}

/// <summary>Limits and clock corrections that apply to every rule. Saved at once.</summary>
public sealed partial class RelationshipSettingsViewModel : EditNode
{
    private readonly WorkspaceSession _session;
    private bool _loading;
    private IReadOnlyList<ClockCorrection> _loaded = [];

    public RelationshipSettingsViewModel(WorkspaceSession session)
    {
        _session = session;
        Corrections = new EditList<ClockCorrectionViewModel>(this);
        session.WorkspaceSwitched += (_, _) => Load();
        session.PropertyChanged += (_, e) =>
        {
            // The clock analysis changes the same corrections; an old list here would undo them when it is saved.
            if (e.PropertyName == nameof(WorkspaceSession.Current) && session.Current is { } workspace && !workspace.Relationships.ClockCorrections.SequenceEqual(_loaded))
            {
                Load();
            }
        };
        if (session.Current is not null)
        {
            Load();
        }

        Changed += (_, _) => Message = null;
    }

    public EditList<ClockCorrectionViewModel> Corrections { get; }

    [ObservableProperty] private int maxHops;
    [ObservableProperty] private double minimumScore;
    [ObservableProperty] private int maxSharedBy;
    [ObservableProperty] private string? message;

    protected override bool IsEdit(string? propertyName) => !_loading && base.IsEdit(propertyName) && propertyName is not nameof(Message);

    [RelayCommand] private void AddCorrection() => Corrections.Add(new ClockCorrectionViewModel());

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Corrections.Any(c => string.IsNullOrWhiteSpace(c.Origin)))
        {
            Message = "Every clock correction needs the name of a source or service.";
            return;
        }

        var settings = _session.Workspace.Relationships with
        {
            MaxHops = Math.Clamp(MaxHops, 0, 5),
            MinimumScore = Math.Clamp(MinimumScore, 0, 1),
            MaxSharedBy = Math.Clamp(MaxSharedBy, 2, 10_000),
            ClockCorrections = Corrections.Select(c => new ClockCorrection(c.Origin.Trim(), TimeSpan.FromMilliseconds(c.Milliseconds))).ToList(),
        };
        await _session.UpdateAsync(w => w with { Relationships = settings });
        Load();
        Message = "Saved.";
    }

    private void Load()
    {
        _loading = true;
        var settings = _session.Workspace.Relationships;
        MaxHops = settings.MaxHops;
        MinimumScore = settings.MinimumScore;
        MaxSharedBy = settings.MaxSharedBy;
        _loaded = settings.ClockCorrections;
        Corrections.Reset(settings.ClockCorrections.Select(c => new ClockCorrectionViewModel { Origin = c.Origin, Milliseconds = c.Correction.TotalMilliseconds }));
        _loading = false;
        Message = null;
    }

}
