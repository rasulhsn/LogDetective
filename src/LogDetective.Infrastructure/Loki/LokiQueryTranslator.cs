using System.Text;
using LogDetective.Domain.Queries;
using LogDetective.Infrastructure.Common;

namespace LogDetective.Infrastructure.Loki;

/// <summary>
/// Translates the remote part of a unified query into LogQL (section 12.3). Line filters are a pre-filter: the
/// connector re-checks every returned record locally, so results match the semantics of every other source.
/// </summary>
public static class LokiQueryTranslator
{
    private const string Re2MetaCharacters = @"\.+*?()|[]{}^$";

    public static string Translate(string selector, LogQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.NativeQuery))
        {
            return query.NativeQuery.Trim();
        }

        var builder = new StringBuilder(selector.Trim());
        if (!string.IsNullOrEmpty(query.SearchText))
        {
            builder.Append(query.CaseSensitive
                ? $" |= {Quote(query.SearchText)}"
                : $" |~ {Quote("(?i)" + EscapeRe2(query.SearchText))}");
        }

        if (!string.IsNullOrWhiteSpace(query.CorrelationValue))
        {
            var variants = IdentifierVariants.For(query.CorrelationValue).Select(EscapeRe2);
            builder.Append($" |~ {Quote("(?i)(" + string.Join('|', variants) + ")")}");
        }

        return builder.ToString();
    }

    /// <summary>A LogQL double-quoted string literal.</summary>
    public static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    /// <summary>Escapes RE2 metacharacters only (RE2 rejects escapes of ordinary characters such as spaces).</summary>
    public static string EscapeRe2(string text)
    {
        var builder = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            if (Re2MetaCharacters.Contains(c))
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>True when the text looks like a stream selector: <c>{label="value", ...}</c>.</summary>
    public static bool IsSelector(string? text) =>
        text is not null && text.TrimStart().StartsWith('{') && text.TrimEnd().EndsWith('}');

    /// <summary>Nanoseconds since the Unix epoch, as Loki expects.</summary>
    public static long ToUnixNanoseconds(DateTimeOffset value) =>
        (value.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) * 100;

    public static DateTimeOffset FromUnixNanoseconds(long nanoseconds) =>
        DateTimeOffset.UnixEpoch.AddTicks(nanoseconds / 100);
}
