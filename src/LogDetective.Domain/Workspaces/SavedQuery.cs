namespace LogDetective.Domain.Workspaces;

/// <summary>A named query definition. The definition is stored as UI-independent values.</summary>
public sealed record SavedQuery
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? Category { get; init; }

    public required QueryDefinition Definition { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Serializable description of a query as the user entered it.</summary>
public sealed record QueryDefinition
{
    public string? SearchText { get; init; }

    public bool UseRegex { get; init; }

    public bool CaseSensitive { get; init; }

    public string? CorrelationValue { get; init; }

    public IReadOnlyList<string> Severities { get; init; } = [];

    /// <summary>Relative range key such as "15m", "1h", "24h", "7d"; null for "all time" or custom.</summary>
    public string? RelativeRange { get; init; }

    public DateTimeOffset? From { get; init; }

    public DateTimeOffset? To { get; init; }

    public IReadOnlyList<string> SourceIds { get; init; } = [];

    /// <summary>Text of an LDQL query. When set, the other values are not used.</summary>
    public string? Ldql { get; init; }

    public override string ToString()
    {
        if (!string.IsNullOrWhiteSpace(Ldql))
        {
            return string.Join(" ", Ldql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            parts.Add(UseRegex ? $"/{SearchText}/" : $"\"{SearchText}\"");
        }

        if (!string.IsNullOrWhiteSpace(CorrelationValue))
        {
            parts.Add($"id={CorrelationValue}");
        }

        if (Severities.Count > 0)
        {
            parts.Add(string.Join("|", Severities));
        }

        if (RelativeRange is not null)
        {
            parts.Add($"last {RelativeRange}");
        }

        return parts.Count == 0 ? "(all records)" : string.Join("  ", parts);
    }
}
