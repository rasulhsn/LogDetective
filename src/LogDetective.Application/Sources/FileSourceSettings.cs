namespace LogDetective.Application.Sources;

/// <summary>Configuration keys understood by the file connector.</summary>
public static class FileSourceSettings
{
    public const string ProviderId = "file";

    /// <summary>File paths separated by '|'. Folders are expanded to the log files they contain.</summary>
    public const string Paths = "paths";

    /// <summary>"auto" or a parser id: "plaintext", "jsonl", "json", "csv".</summary>
    public const string Parser = "parser";

    /// <summary>"auto" or an encoding web name such as "utf-8", "utf-16", "windows-1252".</summary>
    public const string Encoding = "encoding";

    /// <summary>"true" to include rotated siblings (app.log.1, app.log.2.gz, app-2026-12-04.log).</summary>
    public const string IncludeRotated = "includeRotated";

    /// <summary>Optional regex that marks the first line of a record, overriding the parser default (FR-012).</summary>
    public const string RecordStartPattern = "recordStartPattern";

    /// <summary>"local" or "utc": interpretation of timestamps without zone information.</summary>
    public const string UnzonedTimestamps = "unzonedTimestamps";

    public static string JoinPaths(IEnumerable<string> paths) => string.Join('|', paths);

    public static IReadOnlyList<string> SplitPaths(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
