namespace LogDetective.Infrastructure.Common;

/// <summary>
/// Spellings under which an identifier can be stored. Correlation matching normalizes identifiers (a GUID with or
/// without dashes or braces, hex in any case), so a remote pre-filter must look for every spelling, never only one.
/// </summary>
public static class IdentifierVariants
{
    /// <summary>Lower-case variants; use with case-insensitive matching.</summary>
    public static IReadOnlyList<string> For(string identifier)
    {
        var trimmed = identifier.Trim().Trim('{', '}', '(', ')', '"', '\'');
        var variants = new List<string> { trimmed.ToLowerInvariant() };
        if (Guid.TryParse(trimmed, out var guid))
        {
            variants.Add(guid.ToString("D"));
            variants.Add(guid.ToString("N"));
        }

        return variants.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>Variants in lower and upper case, for case-sensitive stores such as keyword fields.</summary>
    public static IReadOnlyList<string> ForCaseSensitive(string identifier) =>
        For(identifier).SelectMany(v => new[] { v, v.ToUpperInvariant() }).Append(identifier.Trim()).Distinct(StringComparer.Ordinal).ToList();
}
