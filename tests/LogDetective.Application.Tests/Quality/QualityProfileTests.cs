using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Rules;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Tests.Quality;

public class QualityProfileTests
{
    private static readonly QualityProfileValidator Validator = new(BuiltInRules.All);

    private static QualityProfile Own() => QualityProfiles.Clone(QualityProfiles.BuiltIn.Single(p => p.Id == "http"), "Shop") with
    {
        FieldAliases = new Dictionary<string, IReadOnlyList<string>> { ["trace_id"] = ["x-trace"] },
        SeverityMappings = new Dictionary<string, LogSeverity> { ["AUDIT"] = LogSeverity.Information },
        Exceptions = [new QualityException("CTX-003", "legacy-billing", "has no version")],
        SensitivePatterns = [new SensitivePattern("Member card", @"\d{4}-\w{2}")],
    };

    [Fact]
    public void Built_in_profiles_are_valid_and_different()
    {
        Assert.Equal(["Background Workers", "Development Environment", "Distributed Microservices", "Event-Driven Systems", "General Purpose", "HTTP/API Services", "Legacy Applications", "OpenTelemetry-Oriented", "Production Applications", "Security and Privacy Review"],
            QualityProfiles.BuiltIn.Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(10, QualityProfiles.BuiltIn.Select(QualityProfiles.Fingerprint).Distinct().Count());
        Assert.All(QualityProfiles.BuiltIn, p =>
        {
            Assert.Empty(Validator.Validate(p));
            Assert.Equal(100, Enum.GetValues<QualityCategory>().Sum(p.WeightOf), 6);
        });
    }

    [Fact]
    public void Export_and_import_keep_every_setting()
    {
        var own = Own();
        var imported = Assert.Single(Validator.Import(QualityProfileValidator.Export([own]), []).Profiles);

        Assert.NotEqual(own.Id, imported.Id);
        Assert.Equal("Shop", imported.Name);
        Assert.Equal("http", imported.BasedOn);
        Assert.Equal(QualityProfiles.Fingerprint(own), QualityProfiles.Fingerprint(imported));
        Assert.Equal("Shop (2)", Assert.Single(Validator.Import(QualityProfileValidator.Export([own]), ["shop"]).Profiles).Name);
    }

    [Theory]
    [InlineData("not json", "damaged")]
    [InlineData("{}", "does not contain")]
    [InlineData("""{"logDetective":"patterns","version":1,"items":[]}""", "patterns")]
    [InlineData("""{"logDetective":"quality-profiles","version":99,"items":[]}""", "newer")]
    [InlineData("""{"logDetective":"quality-profiles","version":1,"items":[]}""", "no profiles")]
    [InlineData("""{"logDetective":"quality-profiles","version":1,"items":[{"id":"x","name":" "}]}""", "needs a name")]
    [InlineData("""{"logDetective":"quality-profiles","version":1,"items":[{"id":"x","name":"a","rules":[{"ruleId":"NOI-007","values":{"size":"big"}}]}]}""", "NOI-007")]
    [InlineData("""{"logDetective":"quality-profiles","version":1,"items":[{"id":"x","name":"a","rules":[{"ruleId":"NOI-007","values":{"tolerated":"30","limit":"20"}}]}]}""", "larger than the tolerated")]
    [InlineData("""{"logDetective":"quality-profiles","version":1,"items":[{"id":"x","name":"a","weights":{"Time":-1}}]}""", "Weight of Time")]
    [InlineData("""{"logDetective":"quality-profiles","version":1,"items":[{"id":"x","name":"a","weights":{"Beauty":1}}]}""", "damaged")]
    [InlineData("""{"logDetective":"quality-profiles","version":1,"items":[{"id":"x","name":"a","vocabulary":{"start":"("}}]}""", "Words for a beginning")]
    [InlineData("""{"logDetective":"quality-profiles","version":1,"items":[{"id":"x","name":"a","fieldAliases":{"trace":["t"]}}]}""", "known names")]
    [InlineData("""{"logDetective":"quality-profiles","version":1,"items":[{"id":"x","name":"a","fieldAliases":{"trace_id":["t"],"span_id":["T"]}}]}""", "listed for")]
    [InlineData("""{"logDetective":"quality-profiles","version":1,"items":[{"id":"x","name":"a","minimumSample":0}]}""", "Smallest number")]
    public void Invalid_files_are_explained(string json, string expected)
    {
        var error = Assert.Throws<InvalidDataException>(() => Validator.Import(json, []));
        Assert.Contains(expected, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Unknown_rules_are_a_remark_and_nulls_are_harmless()
    {
        const string json = """{"logDetective":"quality-profiles","version":1,"items":[{"id":"x","name":"a","unknown":1,"rules":[{"ruleId":"PLUGIN-9"},null],"expectedFields":null,"exceptions":null,"vocabulary":null}]}""";
        var import = Validator.Import(json, []);
        Assert.Contains("PLUGIN-9", Assert.Single(import.Problems).Where);
        Assert.False(import.Problems[0].IsError);
        Assert.Empty(import.Profiles[0].ExpectedFields);
        Assert.NotNull(import.Profiles[0].Vocabulary.Start);
    }

    [Fact]
    public void Restoring_brings_back_the_defaults_of_the_original()
    {
        var own = Own();
        var restored = QualityProfiles.Restore(own);
        Assert.Equal((own.Id, "Shop"), (restored.Id, restored.Name));
        Assert.Equal(QualityProfiles.Fingerprint(QualityProfiles.BuiltIn.Single(p => p.Id == "http")), QualityProfiles.Fingerprint(restored));
    }

    [Fact]
    public void Fingerprint_ignores_names_and_order()
    {
        var a = Own();
        var b = a with { Id = "other", Name = "Other", Description = "x", Rules = a.Rules.Reverse().ToList(), Weights = a.Weights.Reverse().ToDictionary() };
        Assert.Equal(QualityProfiles.Fingerprint(a), QualityProfiles.Fingerprint(b));
        Assert.NotEqual(QualityProfiles.Fingerprint(a), QualityProfiles.Fingerprint(a with { MinimumSample = 21 }));
    }

    [Fact]
    public void Missing_profile_falls_back_to_general()
    {
        Assert.Same(QualityProfiles.General, QualityProfiles.Selected(new QualitySettings { SelectedProfile = "deleted" }));
        var own = Own();
        Assert.Same(own, QualityProfiles.Selected(new QualitySettings { SelectedProfile = own.Id, Profiles = [own] }));
    }
}
