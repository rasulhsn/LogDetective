using CommunityToolkit.Mvvm.ComponentModel;
using LogDetective.Application.Definitions;
using LogDetective.Application.Ldql.Editing;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Detection;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Desktop.ViewModels.Definitions;

public sealed class DetectionRulesViewModel(WorkspaceSession session, IDialogService dialogs, DefinitionValidator validator, LdqlEngine engine, CompletionProvider completion)
    : DefinitionListViewModel<DetectionRule, DetectionRuleItem>(session, dialogs)
{
    public override string Title => "Detection rules";

    public override string Help => "Your own checks. Each rule is an LDQL query, and every row it returns is a finding.";

    protected override string Kind => "detection-rules";

    protected override IReadOnlyList<DetectionRule> Read(Workspace workspace) => workspace.DetectionRules;

    protected override Workspace Write(Workspace workspace, IReadOnlyList<DetectionRule> items) => workspace with { DetectionRules = items };

    protected override string IdOf(DetectionRule item) => item.Id;

    protected override DetectionRule CreateNew(string id) => new()
    {
        Id = id, Name = "Services with many errors",
        Query = "FROM all_sources\nWHERE level >= \"Error\"\nGROUP BY service\nWHERE count > 10".ReplaceLineEndings(),
    };

    protected override DetectionRule Copy(DetectionRule item, string id, string? name = null) => item with { Id = id, Name = name ?? item.Name };

    protected override DetectionRuleItem Edit(DetectionRule item) => new(item, Analyze,
        (text, caret) => completion.Complete(text, caret, new CompletionContext(Session.Workspace.Sources.Where(s => s.IsEnabled).ToList(), [])));

    protected override IReadOnlyList<string> Validate(DetectionRule item) => validator.Validate(item) is { Count: > 0 } problems
        ? problems
        : Analyze(item.Query).Where(d => d.Severity == LdqlSeverity.Error).Select(d => d.ToString()).ToList();

    private IReadOnlyList<LdqlDiagnostic> Analyze(string query) => engine.Analyze(query, Session.Workspace.Sources.Where(s => s.IsEnabled).ToList()).Diagnostics;
}

public sealed partial class DetectionRuleItem : DefinitionItem<DetectionRule>
{
    private readonly Func<string, IReadOnlyList<LdqlDiagnostic>> _analyze;
    private readonly Debounce _analysis = new(TimeSpan.FromMilliseconds(250));

    public DetectionRuleItem(DetectionRule rule, Func<string, IReadOnlyList<LdqlDiagnostic>> analyze, Func<string, int, CompletionResult> complete)
        : base(rule.Id, rule.Name, rule.Description, rule.IsEnabled)
    {
        _analyze = analyze;
        CompletionSource = complete;
        query = rule.Query.ReplaceLineEndings();
        severity = rule.Severity;
    }

    public static IReadOnlyList<FindingSeverity> Severities { get; } = Enum.GetValues<FindingSeverity>();

    public override string Summary => Severity.ToString();

    public Func<string, int, CompletionResult> CompletionSource { get; }

    [ObservableProperty] private string query;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private FindingSeverity severity;

    [ObservableProperty] private IReadOnlyList<LdqlDiagnostic> diagnostics = [];

    protected override bool IsEdit(string? propertyName) => base.IsEdit(propertyName) && propertyName is not nameof(Diagnostics);

    partial void OnQueryChanged(string value) => _analysis.Run(() => Diagnostics = _analyze(Query));

    public override DetectionRule ToDefinition() => new() { Id = Id, Name = Name.Trim(), Description = DescriptionOrNull, Query = Query, Severity = Severity, IsEnabled = IsEnabled };
}
