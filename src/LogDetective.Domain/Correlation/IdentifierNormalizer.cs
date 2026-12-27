namespace LogDetective.Domain.Correlation;

/// <summary>
/// Normalizes identifiers before comparison so that "{ABC-123}", "abc-123" and "ABC123" style
/// variations of the same GUID or hex trace id compare equal.
/// </summary>
public static class IdentifierNormalizer
{
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim().Trim('{', '}', '(', ')', '"', '\'');

        if (Guid.TryParse(trimmed, out var guid))
        {
            return guid.ToString("N");
        }

        // W3C trace ids / span ids are hex and case-insensitive.
        if (IsHex(trimmed))
        {
            return trimmed.ToLowerInvariant();
        }

        return trimmed;
    }

    public static bool AreEqual(string? left, string? right)
    {
        var a = Normalize(left);
        var b = Normalize(right);
        return a is not null && string.Equals(a, b, StringComparison.Ordinal);
    }

    /// <summary>Hexadecimal ids and numbers: connectors look for both cases and both GUID spellings of these.</summary>
    public static bool IsCaseless(string value) =>
        value.Length >= 4 && value.All(c => char.IsAsciiHexDigit(c) || c == '-') &&
        (value == value.ToLowerInvariant() || value == value.ToUpperInvariant());

    private static bool IsHex(string value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return value.Length > 0;
    }
}
