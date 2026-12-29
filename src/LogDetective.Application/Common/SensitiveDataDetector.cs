using System.Text.RegularExpressions;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Common;

/// <summary>
/// Masks likely secrets in texts of the application itself, to keep them out of messages and diagnostics (section 20.3).
/// Confidential values in logs are found by <see cref="Masking.SensitiveValueScanner"/>.
/// </summary>
public static partial class SensitiveDataDetector
{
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

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}")]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"\b(?:\d[ \-]?){12,18}\d\b")]
    private static partial Regex CreditCardCandidateRegex();
}
