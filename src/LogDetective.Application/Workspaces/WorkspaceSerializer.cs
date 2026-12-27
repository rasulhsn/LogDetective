using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Workspaces;

/// <summary>JSON form of workspaces, used for local persistence and for import/export (FR-003, FR-004).</summary>
public static class WorkspaceSerializer
{
    /// <summary>Exports share the version of the workspace document they contain.</summary>
    public static int CurrentFormatVersion => WorkspaceMigrations.CurrentVersion;

    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly JsonSerializerOptions ExportOptions = new(Options) { WriteIndented = true };

    public static string Serialize(Workspace workspace)
    {
        var document = (JsonObject)JsonSerializer.SerializeToNode(workspace, Options)!;
        document[WorkspaceMigrations.VersionProperty] = WorkspaceMigrations.CurrentVersion;
        return document.ToJsonString(Options);
    }

    /// <summary>Reads a stored workspace of any earlier version.</summary>
    public static Workspace Deserialize(string json)
    {
        var document = JsonNode.Parse(json) as JsonObject
                       ?? throw new InvalidDataException("The workspace document is empty.");
        return WorkspaceMigrations.Upgrade(document).Deserialize<Workspace>(Options)
               ?? throw new InvalidDataException("The workspace document is empty.");
    }

    /// <summary>Exports a workspace. Credential references are removed: exports never carry secrets.</summary>
    public static string Export(Workspace workspace)
    {
        var sanitized = workspace with
        {
            Sources = workspace.Sources
                .Select(s => s with { Configuration = s.Configuration with { CredentialReference = null } })
                .ToList(),
        };

        var document = new WorkspaceExportDocument(CurrentFormatVersion, DateTimeOffset.UtcNow, sanitized);
        return JsonSerializer.Serialize(document, ExportOptions);
    }

    public static Workspace Import(string json)
    {
        JsonObject? workspace;
        int version;
        try
        {
            var document = JsonNode.Parse(json) as JsonObject;
            workspace = document?["workspace"] as JsonObject;
            version = document?["formatVersion"]?.GetValue<int>() ?? 1;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("The file is not a valid Log Detective workspace export.", ex);
        }

        if (workspace is null)
        {
            throw new InvalidDataException("The file is not a valid Log Detective workspace export.");
        }

        workspace[WorkspaceMigrations.VersionProperty] = version;
        try
        {
            return WorkspaceMigrations.Upgrade(workspace).Deserialize<Workspace>(Options)!;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The file is not a valid Log Detective workspace export.", ex);
        }
    }

    private sealed record WorkspaceExportDocument(int FormatVersion, DateTimeOffset ExportedAt, Workspace Workspace);
}
