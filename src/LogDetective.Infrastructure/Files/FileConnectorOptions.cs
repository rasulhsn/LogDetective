namespace LogDetective.Infrastructure.Files;

/// <summary>Application-wide defaults for the file connector, updated when user settings change.</summary>
public sealed class FileConnectorOptions
{
    /// <summary>Default interpretation of timestamps without zone when the source does not override it.</summary>
    public bool AssumeUtcForUnzoned { get; set; }

    public int MaxRecordLines { get; set; } = 2_000;

    public int MaxRecordChars { get; set; } = 2 * 1024 * 1024;

    /// <summary>Disk space for the indexes of all files. 0 switches indexing off.</summary>
    public long MaxIndexBytes { get; set; } = 1024L * 1024 * 1024;

    /// <summary>Smaller files are read completely every time; that is fast enough.</summary>
    public long MinIndexedFileBytes { get; set; } = 8 * 1024 * 1024;
}
