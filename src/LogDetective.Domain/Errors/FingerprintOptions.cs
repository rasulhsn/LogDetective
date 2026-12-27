namespace LogDetective.Domain.Errors;

/// <summary>
/// Controls which variable values are normalized before fingerprinting. Configurable because some
/// values (for example line numbers) can identify genuinely different errors (section 17.2).
/// </summary>
public sealed record FingerprintOptions
{
    public bool NormalizeGuids { get; init; } = true;

    public bool NormalizeTimestamps { get; init; } = true;

    public bool NormalizeNumbers { get; init; } = true;

    public bool NormalizeHexAddresses { get; init; } = true;

    public bool NormalizeQuotedValues { get; init; } = true;

    /// <summary>When true, ":line 42" in stack frames is ignored so a code change does not split a group.</summary>
    public bool IgnoreLineNumbers { get; init; } = true;

    /// <summary>Number of stack frames that take part in the fingerprint.</summary>
    public int MaxStackFrames { get; init; } = 8;

    public static FingerprintOptions Default { get; } = new();
}
