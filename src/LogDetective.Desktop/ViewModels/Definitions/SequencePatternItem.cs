using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Definitions;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Desktop.ViewModels.Builder;
using LogDetective.Domain.Sequences;

namespace LogDetective.Desktop.ViewModels.Definitions;

/// <summary>The visual editor of a pattern. It uses the same step editors as the query builder.</summary>
public sealed partial class SequencePatternItem : DefinitionItem<SequencePattern>
{
    private SequencePattern _stored;

    public SequencePatternItem(SequencePattern pattern) : base(pattern.Id, pattern.Name, pattern.Description, true)
    {
        _stored = pattern;
        filter = pattern.Filter ?? string.Empty;
        clause = Create(pattern.Definition);
    }

    public override string Summary => $"Version {_stored.Version}";

    public override bool CanBeDisabled => false;

    [ObservableProperty] private SequenceClauseViewModel clause;

    /// <summary>LDQL condition that limits the records.</summary>
    [ObservableProperty] private string filter;

    public IReadOnlyList<SequencePatternVersion> History => _stored.History;

    /// <summary>Puts an earlier version into the editor. Saving it creates a new version.</summary>
    [RelayCommand]
    private void Restore(SequencePatternVersion? version)
    {
        if (version is not null)
        {
            Filter = version.Filter ?? string.Empty;
            Clause = Create(version.Definition);
        }
    }

    public void ShowStored(SequencePattern stored)
    {
        _stored = stored;
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(History));
    }

    protected override bool IsEdit(string? propertyName) => base.IsEdit(propertyName) && propertyName is not nameof(History);

    public override SequencePattern ToDefinition() => _stored with
    {
        Name = Name.Trim(),
        Description = DescriptionOrNull,
        Definition = SequencePatterns.Print((SequenceClause)Clause.ToClause()),
        Filter = string.IsNullOrWhiteSpace(Filter) ? null : Filter.Trim(),
    };

    private SequenceClauseViewModel Create(string definition)
    {
        // A definition from an edited file can be unreadable; the editor then starts with an empty pattern.
        var parsed = SequencePatterns.Parse(definition) ?? new SequenceClause([new FieldExpression(Application.Fields.FieldPath.Parse("correlation_id"))], [], SequenceFind.Any);
        return Own(new SequenceClauseViewModel(parsed));
    }
}
