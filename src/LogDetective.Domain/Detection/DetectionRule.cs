namespace LogDetective.Domain.Detection;

public enum FindingSeverity
{
    Information = 0,
    Warning = 1,
    Critical = 2,
}

/// <summary>A check written by the user: an LDQL query in which every row of the result is a finding.</summary>
public sealed record DetectionRule
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? Description { get; init; }

    public required string Query { get; init; }

    public FindingSeverity Severity { get; init; } = FindingSeverity.Warning;

    public bool IsEnabled { get; init; } = true;
}

/// <summary>Changed settings of a built-in detector. Settings that are not listed keep their default.</summary>
public sealed record DetectorSettings
{
    public required string DetectorId { get; init; }

    public bool IsEnabled { get; init; } = true;

    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();
}
