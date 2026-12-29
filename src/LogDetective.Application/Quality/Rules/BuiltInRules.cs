namespace LogDetective.Application.Quality.Rules;

/// <summary>The rules that come with the application. Plugins add theirs through the same interface.</summary>
public static class BuiltInRules
{
    public static IReadOnlyList<ILogQualityRule> All { get; } =
    [
        .. TimeRules.All, .. StructureRules.All, .. CorrelationRules.All, .. ErrorRules.All, .. SeverityRules.All, .. SecurityRules.All, .. NoiseRules.All, .. ContextRules.All, .. ReadinessRules.All,
    ];
}
