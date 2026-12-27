using LogDetective.Domain.Correlation;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Domain.Tests;

public class IdentifierNormalizerTests
{
    [Theory]
    [InlineData("{3F2504E0-4F89-11D3-9A0C-0305E82C3301}", "3f2504e04f8911d39a0c0305e82c3301")]
    [InlineData("3f2504e04f8911d39a0c0305e82c3301", "3f2504e04f8911d39a0c0305e82c3301")]
    [InlineData("4BF92F3577B34DA6A3CE929D0E0E4736", "4bf92f3577b34da6a3ce929d0e0e4736")]
    [InlineData("  req-abc-1 ", "req-abc-1")]
    public void Normalizes_identifier_variants(string input, string expected) =>
        Assert.Equal(expected, IdentifierNormalizer.Normalize(input));

    [Fact]
    public void Non_hex_identifiers_stay_case_sensitive() =>
        Assert.False(IdentifierNormalizer.AreEqual("Req-ABC", "req-abc"));
}

public class WorkspaceTests
{
    [Fact]
    public void Duplicating_a_source_never_copies_credentials()
    {
        var source = new LogSource
        {
            Id = "a", Name = "Prod DB", ProviderId = "sqlserver", Type = LogSourceType.SqlServer,
            Configuration = LogSourceConfiguration.From(("host", "db1")) with { CredentialReference = "secret:1" },
        };

        var copy = source.Duplicate("Prod DB (copy)", DateTimeOffset.UtcNow);

        Assert.NotEqual(source.Id, copy.Id);
        Assert.Null(copy.Configuration.CredentialReference);
        Assert.Equal("db1", copy.Configuration.Get("host"));
    }

    [Fact]
    public void WithSource_replaces_in_place_and_appends_new()
    {
        var now = DateTimeOffset.UtcNow;
        var ws = Workspace.Create("W", now);
        var s1 = new LogSource { Id = "1", Name = "one", ProviderId = "file", Type = LogSourceType.File, Configuration = new() };
        var s2 = s1 with { Id = "2", Name = "two" };

        ws = ws.WithSource(s1, now).WithSource(s2, now).WithSource(s1 with { Name = "renamed" }, now);

        Assert.Equal(["renamed", "two"], ws.Sources.Select(s => s.Name));
    }
}
