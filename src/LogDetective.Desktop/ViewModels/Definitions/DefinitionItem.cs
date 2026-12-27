using CommunityToolkit.Mvvm.ComponentModel;
using LogDetective.Desktop.ViewModels.Builder;

namespace LogDetective.Desktop.ViewModels.Definitions;

/// <summary>The editor of one rule, format, field or pattern.</summary>
public abstract partial class DefinitionItem : EditNode
{
    protected DefinitionItem(string id, string name, string? description, bool isEnabled)
    {
        Id = id;
        this.name = name;
        this.description = description ?? string.Empty;
        this.isEnabled = isEnabled;
    }

    public string Id { get; }

    [ObservableProperty] private string name;
    [ObservableProperty] private string description;
    [ObservableProperty] private bool isEnabled;

    /// <summary>True while the editor differs from what is stored.</summary>
    [ObservableProperty] private bool isModified;

    [ObservableProperty] private IReadOnlyList<string> problems = [];

    /// <summary>Short text under the name in the list.</summary>
    public abstract string Summary { get; }

    public virtual bool CanBeDisabled => true;

    protected string? DescriptionOrNull => string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();

    protected override bool IsEdit(string? propertyName) =>
        base.IsEdit(propertyName) && propertyName is not (nameof(IsModified) or nameof(Problems) or nameof(Summary));
}

/// <typeparam name="T">The stored definition.</typeparam>
public abstract class DefinitionItem<T>(string id, string name, string? description, bool isEnabled) : DefinitionItem(id, name, description, isEnabled)
    where T : class
{
    /// <exception cref="FormatException">A value cannot be read.</exception>
    public abstract T ToDefinition();
}
