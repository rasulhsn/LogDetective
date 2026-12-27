using System.Text.RegularExpressions;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Common;

/// <summary>
/// Heuristic detection and masking of likely sensitive values. Used to warn before export (FR-092) and to
/// keep secrets out of diagnostics (section 20.3). Heuristic by nature: absence of findings is not a guarantee.
/// </summary>
public static partial class SensitiveDataDetector
{
    private static readonly (string Name, Regex Pattern)[] Patterns =
    [
        ("Password", PasswordRegex()),
        ("API key / token", ApiKeyRegex()),
        ("Token", TokenRegex()),
        ("Bearer token", BearerRegex()),
        ("Connection string credential", ConnectionStringRegex()),
        ("Private key", PrivateKeyRegex()),
        ("AWS access key", AwsKeyRegex()),
        ("JSON Web Token", JwtRegex()),
        ("E-mail address", EmailRegex()),
    ];

    /// <summary>Scans up to <paramref name="maxRecords"/> records and returns finding counts by kind.</summary>
    public static IReadOnlyDictionary<string, int> Scan(IEnumerable<LogEntry> entries, int maxRecords = 50_000)
    {
        var findings = new Dictionary<string, int>();
        var scanned = 0;
        foreach (var entry in entries)
        {
            if (++scanned > maxRecords)
            {
                break;
            }

            var text = entry.RawRecord ?? entry.Body;
            foreach (var (name, pattern) in Patterns)
            {
                if (pattern.IsMatch(text))
                {
                    findings[name] = findings.GetValueOrDefault(name) + 1;
                }
            }

            if (CreditCardCandidateRegex().Matches(text).Any(m => PassesLuhn(m.Value)))
            {
                findings["Payment card number"] = findings.GetValueOrDefault("Payment card number") + 1;
            }
        }

        return findings;
    }

    /// <summary>Masks secret values (passwords, tokens, keys) in diagnostic text.</summary>
    public static string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var masked = PasswordRegex().Replace(text, m => m.Groups["key"].Value + m.Groups["sep"].Value + "***");
        masked = ConnectionStringRegex().Replace(masked, m => m.Groups["key"].Value + "=***");
        masked = ApiKeyRegex().Replace(masked, m => m.Groups["key"].Value + m.Groups["sep"].Value + "***");
        masked = TokenRegex().Replace(masked, m => m.Groups["key"].Value + m.Groups["sep"].Value + "***");
        masked = BearerRegex().Replace(masked, "Bearer ***");
        masked = JwtRegex().Replace(masked, "***jwt***");
        return masked;
    }

    public static string MaskCardNumbers(string text, string mask) =>
        CreditCardCandidateRegex().Replace(text, m => PassesLuhn(m.Value) ? mask : m.Value);

    private static bool PassesLuhn(string candidate)
    {
        var digits = candidate.Where(char.IsAsciiDigit).Select(c => c - '0').ToArray();
        if (digits.Length is < 13 or > 19)
        {
            return false;
        }

        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i];
            if (i % 2 == 1)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
        }

        return sum % 10 == 0;
    }

    [GeneratedRegex(@"(?<key>""?(?:password|passwd|pwd|secret)""?)(?<sep>\s*[:=]\s*)(?!\*\*\*)""?[^\s"",;&]{1,200}", RegexOptions.IgnoreCase)]
    private static partial Regex PasswordRegex();

    [GeneratedRegex(@"(?<key>""?(?:api[_-]?key|access[_-]?token|refresh[_-]?token|client[_-]?secret|x-api-key)""?)(?<sep>\s*[:=]\s*)(?!\*\*\*)""?[A-Za-z0-9_\-\.]{8,}", RegexOptions.IgnoreCase)]
    private static partial Regex ApiKeyRegex();

    /// <summary>"token" is also an ordinary word, so its value must look like a secret: long and with a digit.</summary>
    [GeneratedRegex(@"(?<key>\b(?:(?:auth|session|id|csrf)[_-]?)?token""?)(?<sep>\s*[:=]\s*)(?!\*\*\*)""?(?=[A-Za-z0-9_\-\.]*\d)[A-Za-z0-9_\-\.]{8,}", RegexOptions.IgnoreCase)]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9\-_\.=]{12,}", RegexOptions.IgnoreCase)]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"(?<key>(?:User ID|Uid|Password|Pwd))\s*=\s*[^;""]+", RegexOptions.IgnoreCase)]
    private static partial Regex ConnectionStringRegex();

    [GeneratedRegex(@"-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----")]
    private static partial Regex PrivateKeyRegex();

    [GeneratedRegex(@"\bAKIA[0-9A-Z]{16}\b")]
    private static partial Regex AwsKeyRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}")]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"\b(?:\d[ \-]?){12,18}\d\b")]
    private static partial Regex CreditCardCandidateRegex();
}
