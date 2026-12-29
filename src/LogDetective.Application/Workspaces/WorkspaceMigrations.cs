using System.Text.Json.Nodes;

namespace LogDetective.Application.Workspaces;

/// <summary>
/// Upgrades stored workspace documents step by step. A document without a version is version 1. Add a step when a
/// change cannot be read by the current model; new optional properties need no conversion but do need a new version,
/// so an older application refuses the file instead of silently losing them.
/// </summary>
public static class WorkspaceMigrations
{
    public const string VersionProperty = "schemaVersion";

    private static readonly Action<JsonObject>[] Steps =
    [
        // 1 -> 2: parser profiles, virtual fields, sequence patterns, correlation rules and LDQL queries (all optional).
        _ => { },

        // 2 -> 3: settings of the clock analysis and the switch for clock corrections (optional).
        _ => { },

        // 3 -> 4: profiles, selected profile and prices of the log quality analysis (optional).
        _ => { },
    ];

    public static int CurrentVersion => Steps.Length + 1;

    /// <exception cref="InvalidDataException">The document was written by a newer version.</exception>
    public static JsonObject Upgrade(JsonObject document)
    {
        var version = document[VersionProperty] is JsonValue value && value.TryGetValue<int>(out var v) ? v : 1;
        if (version > CurrentVersion)
        {
            throw new InvalidDataException(
                $"The workspace was saved by a newer version of Log Detective (schema {version}). Update the application to open it.");
        }

        for (; version < CurrentVersion; version++)
        {
            Steps[Math.Max(version, 1) - 1](document);
        }

        document[VersionProperty] = CurrentVersion;
        return document;
    }
}
