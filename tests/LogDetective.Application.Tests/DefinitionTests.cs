using LogDetective.Application.Definitions;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Workspaces;
using LogDetective.Domain.Detection;
using LogDetective.Domain.Fields;
using LogDetective.Domain.Relationships;
using LogDetective.Domain.Sequences;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Tests;

public class DefinitionTests
{
    private readonly DefinitionValidator _validator = new(new RecordExpressions(new WorkspaceDefinitions(), TimeProvider.System));

    [Fact]
    public void Definitions_survive_a_file_and_only_their_own_kind_is_read()
    {
        var json = DefinitionFile.Write("correlation-rules", CorrelationRule.Standard);
        var read = DefinitionFile.Read<CorrelationRule>("correlation-rules", json);
        Assert.Equal(CorrelationRule.Standard.Select(r => r.Id), read.Select(r => r.Id));
        Assert.Equal("parent_span_id", read[1].Parts[1].TargetFields[0].Expression);
        Assert.Contains("correlation-rules", Assert.Throws<InvalidDataException>(() => DefinitionFile.Read<VirtualField>("virtual-fields", json)).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"logDetective\":\"x\"}")]
    [InlineData("{\"logDetective\":\"x\",\"version\":99,\"items\":[]}")]
    [InlineData("{\"logDetective\":\"x\",\"version\":1,\"items\":[null]}")]
    [InlineData("{\"logDetective\":\"x\",\"version\":1,\"items\":[{\"name\":\"no id\"}]}")]
    [InlineData("{\"logDetective\":5,\"version\":1,\"items\":[]}")]
    public void Damaged_files_are_rejected_with_one_kind_of_error(string json) =>
        Assert.Throws<InvalidDataException>(() => DefinitionFile.Read<CorrelationRule>("x", json));

    [Theory]
    [InlineData("2x", "1", "start with a letter")]
    [InlineData("where", "1", "query language")]
    [InlineData("service", "1", "standard field")]
    [InlineData("OTHER", "1", "already called")]
    [InlineData("a", "lower(", "not valid")]
    [InlineData("a", "a", "refers to itself")]
    [InlineData("a", "lower(other)", null)]
    public void Virtual_fields_are_checked_before_they_are_saved(string name, string expression, string? problem)
    {
        var field = new VirtualField { Id = "1", Name = name, Expression = expression };
        var errors = _validator.Validate(field, [new() { Id = "2", Name = "other", Expression = "message" }, field]);
        Assert.Equal(problem is null, errors.Count == 0);
        Assert.True(problem is null || errors[0].Contains(problem), string.Join(" ", errors));
    }

    [Fact]
    public void Rules_and_patterns_are_checked()
    {
        Assert.All(CorrelationRule.Standard, r => Assert.Empty(_validator.Validate(r)));
        Assert.Contains(_validator.Validate(new CorrelationRule { Id = "a", Name = "", Weight = 2 }), e => e.Contains("strength"));
        Assert.Single(_validator.Validate(new CorrelationRule { Id = "a", Name = "x", Parts = [new([new("lower(")])] }));
        Assert.Empty(_validator.Validate(new DetectionRule { Id = "a", Name = "x", Query = "FROM all_sources WHERE level = \"Error\"" }));
        Assert.NotEmpty(_validator.Validate(new DetectionRule { Id = "a", Name = "x", Query = "DELETE" }));
        foreach (var template in SequencePatterns.Templates)
        {
            Assert.Empty(_validator.Validate(new SequencePattern { Id = "a", Name = "x", Definition = template.Definition }));
            var clause = SequencePatterns.Parse(template.Definition);
            Assert.NotNull(clause);
            Assert.Equal(SequencePatterns.Print(clause), SequencePatterns.Print(SequencePatterns.Parse(SequencePatterns.Print(clause))!));
        }

        // A definition is one clause: it cannot add others to the query.
        Assert.Null(SequencePatterns.Parse(SequencePatterns.Templates[0].Definition + " LIMIT 1"));
    }

    [Fact]
    public void A_changed_pattern_becomes_a_new_version()
    {
        var pattern = new SequencePattern { Id = "p", Name = "x", Definition = "one" };
        Assert.Same(pattern, pattern.Revise("one", null, DateTimeOffset.UnixEpoch));
        var changed = pattern.Revise("two", "a = 1", DateTimeOffset.UnixEpoch).Revise("three", null, DateTimeOffset.UnixEpoch);
        Assert.Equal((3, 2, "two"), (changed.Version, changed.History.Count, changed.History[0].Definition));
    }

    [Fact]
    public void Workspaces_keep_new_definitions_and_old_ones_get_the_standard_rules()
    {
        var workspace = Workspace.Create("w", DateTimeOffset.UnixEpoch) with
        {
            CorrelationRules = [], SequencePatterns = [new() { Id = "p", Name = "x", Definition = SequencePatterns.Templates[0].Definition }],
            Relationships = new() { ClockCorrections = [new("db", TimeSpan.FromMilliseconds(-250))] },
            Detectors = [new() { DetectorId = "burst", Values = new Dictionary<string, string> { ["window"] = "1m" } }],
            View = new() { GraphPositions = new Dictionary<string, GraphPosition> { ["web"] = new(0.1, 0.2) } },
        };
        var read = WorkspaceSerializer.Deserialize(WorkspaceSerializer.Serialize(workspace));
        Assert.Empty(read.CorrelationRules);
        Assert.Equal(TimeSpan.FromMilliseconds(-250), read.Relationships.ClockCorrections[0].Correction);
        Assert.Equal("1m", read.Detectors[0].Values["window"]);
        Assert.Equal(0.2, read.View.GraphPositions["web"].Y);

        var old = WorkspaceSerializer.Deserialize("""{"id":"a","name":"old","createdAt":"2025-01-01T00:00:00Z","updatedAt":"2025-01-01T00:00:00Z"}""");
        Assert.Equal(3, old.CorrelationRules.Count);
    }
}
