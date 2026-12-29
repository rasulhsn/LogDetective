using LogDetective.Application.Masking;
using LogDetective.Application.Quality.Records;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality.Rules;

/// <summary>
/// Whether confidential values were written. One rule per kind, because the consequences differ. Findings contain only where
/// a value was found, never the value. Whether a secret still works is not tested.
/// </summary>
internal static class SecurityRules
{
    private const string Everything = "All records, including damaged ones";

    public static IReadOnlyList<ILogQualityRule> All { get; } =
    [
        Secret("SEC-001", SensitiveKinds.Password, "Passwords", "Never write passwords, not even wrong ones: a typing error is close to the right one."),
        Secret("SEC-002", SensitiveKinds.ApiKey, "API keys and secret keys", "Write the name or the last four characters of a key if you need to know which one was used."),
        Secret("SEC-003", SensitiveKinds.AccessToken, "Access tokens", "Remove headers and bodies that contain tokens before they are written. Write the subject or the client ID instead."),
        Secret("SEC-004", SensitiveKinds.RefreshToken, "Refresh tokens", "Remove answers of the token endpoint from the logs. A refresh token is valid for a long time."),
        Secret("SEC-005", SensitiveKinds.Authorization, "Authorization headers", "Exclude the header Authorization in the logging of requests. Most libraries have a list of headers to hide."),
        Secret("SEC-006", SensitiveKinds.Jwt, "JSON Web Tokens", "Write single claims that you need, not the token. Its content can be read by everybody, and its signature gives access."),
        Secret("SEC-007", SensitiveKinds.ConnectionString, "Connection strings with a password", "Write only server and database. Use a login without a password where the platform offers it."),
        Secret("SEC-008", SensitiveKinds.Session, "Session IDs and cookies", "Write a hash of the session ID when you need to follow a session.", QualitySeverity.High),
        Secret("SEC-009", SensitiveKinds.PrivateKey, "Private keys", "Remove the output at once and replace the key pair."),
        Secret("SEC-010", SensitiveKinds.UrlParameter, "Secrets in URLs", "Send secrets in a header or in the body. URLs are also written by proxies, browsers and web servers."),
        Secret("SEC-011", SensitiveKinds.CustomSecret, "Confidential fields of the application", "Hide the field in the logging library. The names and patterns come from your profile."),
        Personal("PII-001", SensitiveKinds.Email, "E-mail addresses", "Write an internal user ID instead of the address."),
        Personal("PII-002", SensitiveKinds.Phone, "Phone numbers", "Write an internal ID, or only the last digits."),
        Personal("PII-003", SensitiveKinds.Card, "Payment card numbers", "Write at most the last four digits. The rules of the card industry forbid more in logs.", QualitySeverity.Critical),
        Personal("PII-004", SensitiveKinds.PersonalId, "Personal identifiers", "Write an internal ID that means nothing outside of your system."),
    ];

    private static QualityRule Secret(string id, SensitiveKind kind, string title, string recommendation, QualitySeverity severity = QualitySeverity.Critical) => Create(new QualityRuleInfo
    {
        Id = id, Category = QualityCategory.Security, Severity = severity, Cost = QualityRuleCost.High, Weight = 2, Limit = 1, Ceiling = 50, IsHeuristic = true, Applicability = Everything,
        Title = title + " in the logs", Description = $"A value was found that looks like: {kind.Name.ToLowerInvariant()}. It may be a false alarm; it was not tried out.",
        Impact = "Everybody who can read the logs, their copies and their backups can use it. Logs are protected less than the systems they come from.",
        Recommendation = recommendation + " Replace what was already written: treat it as known to others.",
        Verification = "Share of records with such a value. One record is enough to halve the score of this rule.",
        Reference = QualityReference.OwaspLogging, Topic = QualityTopic.SensitiveData,
    }, kind);

    private static QualityRule Personal(string id, SensitiveKind kind, string title, string recommendation, QualitySeverity severity = QualitySeverity.Medium) => Create(new QualityRuleInfo
    {
        Id = id, Category = QualityCategory.Security, Severity = severity, Cost = QualityRuleCost.High, Limit = severity == QualitySeverity.Critical ? 1 : 20, Ceiling = severity == QualitySeverity.Critical ? 50 : 90, IsHeuristic = true, Applicability = Everything,
        Title = title + " in the logs", Description = $"A value was found that looks like: {kind.Name.ToLowerInvariant()}. It can identify a person.",
        Impact = "Personal data in logs falls under the same duties as in a database: a purpose, a period and deletion. This check does not say whether you fulfil them.",
        Recommendation = recommendation,
        Verification = "Share of records with such a value.", Reference = QualityReference.OwaspLogging, Topic = QualityTopic.SensitiveData,
    }, kind);

    private static QualityRule Create(QualityRuleInfo info, SensitiveKind kind) => new(info, c =>
    {
        if (c.IsMasked)
        {
            c.Finish(_ => RuleResult.Unavailable("Masking replaced confidential values before the records were loaded. Analyze the sources instead of the loaded records."));
            return;
        }

        if (kind == SensitiveKinds.CustomSecret && c.Profile.SensitiveFields.Count == 0 && !c.Profile.SensitivePatterns.Any(p => !p.IsPersonal))
        {
            c.Finish(_ => RuleResult.NotApplicable("The profile lists no fields or patterns of the application."));
            return;
        }

        c.Judge(r =>
        {
            foreach (var match in r.Sensitive)
            {
                if (match.Kind == kind)
                {
                    return RuleVerdict.Bad(match.Field is { } field ? $"in {field}" : "in the text");
                }
            }

            return RuleVerdict.Good;
        });
    });
}
