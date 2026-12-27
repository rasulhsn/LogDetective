using System.Text.Json;
using System.Text.Json.Serialization;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Workspaces;

/// <summary>JSON form of workspaces, used for local persistence and for import/export (FR-003, FR-004).</summary>
public static class WorkspaceSerializer
{
    public const int CurrentFormatVersion = 1;

    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly JsonSerializerOptions ExportOptions = new(Options) { WriteIndented = true };

    public static string Serialize(Workspace workspace) => JsonSerializer.Serialize(workspace, Options);

    public static Workspace Deserialize(string json) =>
        JsonSerializer.Deserialize<Workspace>(json, Options)
        ?? throw new InvalidDataException("The workspace document is empty.");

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
        WorkspaceExportDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<WorkspaceExportDocument>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The file is not a valid Log Detective workspace export.", ex);
        }

        if (document?.Workspace is null)
        {
            throw new InvalidDataException("The file is not a valid Log Detective workspace export.");
        }

        if (document.FormatVersion > CurrentFormatVersion)
        {
            throw new InvalidDataException(
                $"The workspace was exported by a newer version (format {document.FormatVersion}).");
        }

        return document.Workspace;
    }

    private sealed record WorkspaceExportDocument(int FormatVersion, DateTimeOffset ExportedAt, Workspace Workspace);
}
