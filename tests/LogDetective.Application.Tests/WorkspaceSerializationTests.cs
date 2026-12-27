using LogDetective.Application.Workspaces;
using LogDetective.Domain.Fields;
using LogDetective.Domain.Parsing;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Tests;

public class WorkspaceSerializationTests
{
    private const string Version1 =
        """
        {"id":"w1","name":"Old","createdAt":"2026-01-01T00:00:00+00:00","updatedAt":"2026-01-01T00:00:00+00:00",
         "sources":[{"id":"s1","name":"app","providerId":"file","type":"File","isEnabled":true,"createdAt":"2026-01-01T00:00:00+00:00",
                     "configuration":{"settings":{"paths":"a.log"}}}],
         "savedQueries":[],"bookmarks":[],"notes":[],"ignoredErrorFingerprints":["f1"]}
        """;

    [Fact]
    public void A_document_without_a_version_is_upgraded()
    {
        var workspace = WorkspaceSerializer.Deserialize(Version1);
        Assert.Equal("app", Assert.Single(workspace.Sources).Name);
        Assert.Equal("f1", Assert.Single(workspace.IgnoredErrorFingerprints));
        Assert.Empty(workspace.ParserProfiles);
        Assert.Contains($"\"schemaVersion\":{WorkspaceMigrations.CurrentVersion}", WorkspaceSerializer.Serialize(workspace));
    }

    [Fact]
    public void A_document_from_a_newer_version_is_refused() =>
        Assert.Throws<InvalidDataException>(() => WorkspaceSerializer.Deserialize("""{"schemaVersion":999,"id":"x","name":"y"}"""));

    [Fact]
    public void Version_1_exports_can_be_imported() =>
        Assert.Equal("Old", WorkspaceSerializer.Import($$"""{"formatVersion":1,"exportedAt":"2026-01-01T00:00:00+00:00","workspace":{{Version1}}}""").Name);

    [Fact]
    public void Definitions_survive_export_and_import()
    {
        var workspace = Workspace.Create("w", DateTimeOffset.UtcNow) with
        {
            ParserProfiles = [new ParserProfile { Id = "p", Name = "P", Pattern = "(?<message>.*)", LevelMap = new Dictionary<string, string> { ["E"] = "Error" } }],
            VirtualFields = [new VirtualField { Id = "v", Name = "order_id", Expression = "lower(order)" }],
        };

        var copy = WorkspaceSerializer.Import(WorkspaceSerializer.Export(workspace));
        Assert.Equal("Error", Assert.Single(copy.ParserProfiles).LevelMap["E"]);
        Assert.Equal("lower(order)", Assert.Single(copy.VirtualFields).Expression);
    }
}
