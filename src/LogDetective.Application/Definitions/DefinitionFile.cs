using System.Text.Json;
using System.Text.Json.Nodes;
using LogDetective.Application.Workspaces;

namespace LogDetective.Application.Definitions;

/// <summary>
/// The file format in which rules, patterns and formats are shared between workspaces. The kind is part of the file, so
/// a pattern cannot be imported as a rule by mistake.
/// </summary>
public static class DefinitionFile
{
    private const int Version = 1;

    /// <summary>Definitions are small; a larger file is not one of them.</summary>
    public const int MaxBytes = 5 * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new(WorkspaceSerializer.Options) { WriteIndented = true };

    public static string Write<T>(string kind, IReadOnlyList<T> items) => new JsonObject
    {
        ["logDetective"] = kind,
        ["version"] = Version,
        ["items"] = JsonSerializer.SerializeToNode(items, Options),
    }.ToJsonString(Options);

    /// <exception cref="InvalidDataException">The file does not contain definitions of this kind.</exception>
    public static IReadOnlyList<T> Read<T>(string kind, string json)
    {
        if (json.Length > MaxBytes)
        {
            throw new InvalidDataException("The file is too large to be a definition file.");
        }

        try
        {
            if (JsonNode.Parse(json) is not JsonObject document || document["logDetective"]?.GetValue<string>() is not { } actual || document["items"] is not JsonArray items)
            {
                throw new InvalidDataException("The file does not contain Log Detective definitions.");
            }

            if (actual != kind)
            {
                throw new InvalidDataException($"The file contains '{actual}', not '{kind}'.");
            }

            if (document["version"]?.GetValue<int>() is not (>= 1 and <= Version))
            {
                throw new InvalidDataException("The file was written by a newer version of Log Detective.");
            }

            var result = items.Deserialize<List<T>>(Options)!;
            return result.Contains(default!) ? throw new InvalidDataException("The file contains an empty definition.") : result;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or NotSupportedException)
        {
            throw new InvalidDataException("The file is damaged: " + ex.Message, ex);
        }
    }
}
