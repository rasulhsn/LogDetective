namespace LogDetective.Application.Masking;

/// <summary>User preferences for hiding sensitive values in everything the application shows or writes.</summary>
public sealed record MaskingOptions
{
    /// <summary>Off by default: an investigator normally needs the original values.</summary>
    public bool IsEnabled { get; init; }

    /// <summary>Ids of built-in rules that are switched off. New built-in rules are therefore on by default.</summary>
    public IReadOnlyList<string> DisabledRules { get; init; } = [];

    /// <summary>Field names whose whole value is hidden, wherever they occur in nested data.</summary>
    public IReadOnlyList<string> SensitiveFields { get; init; } =
        ["password", "passwd", "pwd", "secret", "client_secret", "access_token", "refresh_token", "api_key", "authorization", "cookie", "set-cookie"];

    public IReadOnlyList<CustomMaskingRule> CustomRules { get; init; } = [];
}

public sealed record CustomMaskingRule(string Name, string Pattern);
