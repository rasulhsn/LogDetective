using LogDetective.Application.Common;
using LogDetective.Application.Fields;
using LogDetective.Application.Masking;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Tests;

public class FieldTests
{
    private static object? Read(LogEntry entry, string path) => new FieldResolver().Compile(path)(entry);

    private static LogEntry WithAttributes(params (string Key, object? Value)[] values) =>
        TestData.Entry(attributes: values.ToDictionary(v => v.Key, v => v.Value));

    [Theory]
    [InlineData("correlationId")]
    [InlineData("correlation_id")]
    [InlineData("CorrelationID")]
    public void Known_fields_ignore_case_and_underscores(string name) =>
        Assert.Equal("c-1", Read(TestData.Entry(correlationId: "c-1"), name));

    [Fact]
    public void Nested_values_are_read_by_path()
    {
        var entry = WithAttributes(("order", new Dictionary<string, object?>
        {
            ["items"] = new List<object?> { new Dictionary<string, object?> { ["sku"] = "A1" } },
        }));

        Assert.Equal("A1", Read(entry, "order.items[0].sku"));
        Assert.Null(Read(entry, "order.items[3].sku"));
        Assert.Null(Read(entry, "order.missing.sku"));
    }

    [Fact]
    public void A_key_that_contains_dots_wins_over_a_nested_path()
    {
        var entry = WithAttributes(("http.status", 500L), ("http", new Dictionary<string, object?> { ["status"] = 200L }));
        Assert.Equal(500L, Read(entry, "http.status"));
    }

    [Fact]
    public void An_unknown_level_is_a_missing_value() =>
        Assert.Null(Read(TestData.Entry(severity: LogSeverity.Unknown), "level"));

    [Theory]
    [InlineData("$.a..b")]
    [InlineData("$.a[*]")]
    [InlineData("a[")]
    [InlineData("")]
    public void Unsupported_paths_are_rejected(string path) => Assert.NotNull(FieldPath.Validate(path));

    [Fact]
    public void A_json_path_equals_the_dotted_path() =>
        Assert.Equal(FieldPath.Parse("a.b[2].c").ToString(), FieldPath.Parse("$.a['b'][2].c").ToString());

    [Fact]
    public void A_duration_is_read_only_when_its_unit_is_known()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(35), SpanTiming.TryRead(WithAttributes(("durationMs", 35L)))?.Duration);
        Assert.Equal(TimeSpan.FromSeconds(1.5), SpanTiming.TryRead(WithAttributes(("duration", "1.5s")))?.Duration);
        Assert.Null(SpanTiming.TryRead(WithAttributes(("duration", 35L))));
    }

    [Theory]
    [InlineData(90, "90s")]
    [InlineData(120, "2m")]
    [InlineData(86400, "1d")]
    public void Durations_round_trip(int seconds, string text)
    {
        Assert.Equal(text, DurationText.Format(TimeSpan.FromSeconds(seconds)));
        Assert.True(DurationText.TryParse(text, out var parsed));
        Assert.Equal(seconds, parsed.TotalSeconds);
    }

    [Fact]
    public void A_catastrophic_pattern_runs_in_linear_time()
    {
        var regex = SafeRegex.Create("^(a+)+$");
        Assert.True(regex.IsLinearTime);
        Assert.False(regex.IsMatch(new string('a', 50_000) + "!"));
        Assert.Equal(0, regex.Timeouts);
    }

    [Fact]
    public void A_backtracking_pattern_times_out_and_is_counted()
    {
        var regex = SafeRegex.Create(@"^(?=(a+)+$)\w");
        Assert.False(regex.IsLinearTime);
        Assert.False(regex.IsMatch(new string('a', 60) + "!"));
        Assert.Equal(1, regex.Timeouts);
    }
}

public class MaskingTests
{
    private static SensitiveDataMasker Masker(MaskingOptions options)
    {
        var masker = new SensitiveDataMasker();
        masker.Configure(options with { IsEnabled = true });
        return masker;
    }

    [Fact]
    public void Nothing_changes_while_masking_is_off()
    {
        var entry = TestData.Entry("password=abc a@b.com");
        Assert.Same(entry, new SensitiveDataMasker().Apply(entry));
    }

    [Theory]
    [InlineData("login password=hunter2 ok", "hunter2")]
    [InlineData("""{"access_token": "abc 123", "x": 1}""", "abc 123")]
    [InlineData("mail to jane.doe@example.com", "jane.doe")]
    [InlineData("card 4111 1111 1111 1111 used", "4111")]
    [InlineData("Authorization: Bearer abcdefghijklmnop", "abcdefghijklmnop")]
    public void Secrets_are_hidden_in_text(string text, string secret) =>
        Assert.DoesNotContain(secret, Masker(new MaskingOptions()).Apply(text));

    [Fact]
    public void Sensitive_fields_are_hidden_inside_nested_values()
    {
        var entry = TestData.Entry(attributes: new Dictionary<string, object?>
        {
            ["user"] = new Dictionary<string, object?> { ["apiKey"] = "k-1", ["name"] = "Ann" },
        });

        var user = (IReadOnlyDictionary<string, object?>)Masker(new MaskingOptions()).Apply(entry).Attributes["user"]!;
        Assert.Equal("***", user["apiKey"]);
        Assert.Equal("Ann", user["name"]);
    }

    [Fact]
    public void Custom_rules_apply_and_built_in_rules_can_be_switched_off()
    {
        var masker = Masker(new MaskingOptions { DisabledRules = ["email"], CustomRules = [new("customer", @"CUST-\d+")] });
        Assert.Equal("*** a@b.com", masker.Apply("CUST-42 a@b.com"));
    }

    [Fact]
    public void An_invalid_custom_rule_is_rejected() =>
        Assert.ThrowsAny<ArgumentException>(() => Masker(new MaskingOptions { CustomRules = [new("bad", "(")] }));
}
