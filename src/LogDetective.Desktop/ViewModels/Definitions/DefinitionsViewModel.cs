using CommunityToolkit.Mvvm.ComponentModel;
using LogDetective.Desktop.Navigation;

namespace LogDetective.Desktop.ViewModels.Definitions;

/// <summary>The page on which formats, fields and rules of the workspace are edited.</summary>
public sealed partial class DefinitionsViewModel : ObservableObject, INavigationAware
{
    public DefinitionsViewModel(ParserProfilesViewModel parsers, VirtualFieldsViewModel fields, CorrelationRulesViewModel correlation, DetectionRulesViewModel detection)
    {
        Parsers = parsers;
        Fields = fields;
        Correlation = correlation;
        Detection = detection;
        Lists = [parsers, fields, correlation, detection];
        selected = parsers;
    }

    public ParserProfilesViewModel Parsers { get; }

    public VirtualFieldsViewModel Fields { get; }

    public CorrelationRulesViewModel Correlation { get; }

    public DetectionRulesViewModel Detection { get; }

    public IReadOnlyList<DefinitionListViewModel> Lists { get; }

    [ObservableProperty] private DefinitionListViewModel selected;

    public void OnNavigatedTo()
    {
        Parsers.EnsureLoaded();
        Fields.EnsureLoaded();
        Correlation.EnsureLoaded();
        Detection.EnsureLoaded();
    }
}
