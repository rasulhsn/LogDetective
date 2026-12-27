namespace LogDetective.Infrastructure.Files;

/// <summary>Application-wide defaults for the file connector, updated when user settings change.</summary>
public sealed class FileConnectorOptions
{
    /// <summary>Default interpretation of timestamps without zone when the source does not override it.</summary>
    public bool AssumeUtcForUnzoned { get; set; }

    public int MaxRecordLines { get; set; } = 2_000;

    public int MaxRecordChars { get; set; } = 2 * 1024 * 1024;
}
