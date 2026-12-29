using LogDetective.Application.Quality;
using LogDetective.Domain.Quality;

namespace Sample.Plugin;

/// <summary>A log quality rule that judges every record on its own.</summary>
public static class SqlTextRule
{
    private static readonly string[] Beginnings = ["SELECT ", "INSERT INTO ", "UPDATE ", "DELETE FROM "];

    public static ILogQualityRule Create() => QualityRule.ForRecords(
        new QualityRuleInfo
        {
            Id = SamplePlugin.Id + ".sql-text",
            Title = "SQL statement in the message",
            Description = "Messages that begin with a complete SQL statement.",
            Category = QualityCategory.Noise,
            Severity = QualitySeverity.Low,
            Applicability = "Records with a message.",
            Impact = "Every statement becomes its own message, so equal events cannot be counted together.",
            Recommendation = "Write the name of the query and its duration, and the statement only at Debug level.",
            Verification = "The share of messages that begin with a statement is counted again.",
            Limit = 20,
        },
        record => record.Entry.Body is not { Length: > 0 } message
            ? RuleVerdict.NotApplicable
            : RuleVerdict.Of(!Beginnings.Any(b => message.StartsWith(b, StringComparison.OrdinalIgnoreCase)), "SQL statement"));
}
