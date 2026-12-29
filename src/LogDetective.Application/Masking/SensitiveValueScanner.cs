using System.Buffers;
using System.Buffers.Text;
using System.Text;
using LogDetective.Application.Common;
using LogDetective.Application.Fields;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Masking;

/// <summary>
/// Finds confidential values in a text and returns only where they are. A hit needs more than its shape wherever that is
/// possible: a card number must pass its check digit, a token must have a readable header, and a field name such as
/// <c>password</c> must be followed by something that is not an ordinary word. Nothing is sent anywhere, so whether a
/// secret still works is unknown.
/// </summary>
/// <remarks>
/// One pass without backtracking, so the time grows with the length of the text only. Patterns of the user run with the
/// limits of <see cref="SafeRegex"/>. Can be used by several threads at once.
/// </remarks>
public sealed class SensitiveValueScanner
{
    public const string Mask = "***";

    /// <summary>The built-in kinds without configuration.</summary>
    public static SensitiveValueScanner Default { get; } = new();

    private const int MaxValueLength = 8_000;
    private const int MaxKeyLength = 80;
    private const int ConnectionStringReach = 1_000;

    private static readonly SearchValues<char> Separators = SearchValues.Create("=:");

    private static readonly SearchValues<string> Marks = SearchValues.Create(
        ["-----BEGIN ", "earer ", "asic ", "eyJ", "://", "AKIA", "ASIA", "ghp_", "gho_", "ghs_", "github_pat_", "glpat-", "xoxb-", "xoxp-", "xoxa-", "AIza", "sk_live_", "rk_live_", "npm_"],
        StringComparison.Ordinal);

    private static readonly HashSet<string> OrdinaryWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "null", "none", "nil", "empty", "true", "false", "undefined", "string", "hidden", "masked", "redacted", "filtered", "removed", "secret", "password", "token", "unknown", "default",
        "incorrect", "invalid", "wrong", "expired", "missing", "required", "changed", "reset", "is", "was", "are", "has", "must", "too", "does", "not", "no", "for", "from", "failed", "rejected",
        "accepted", "ok", "correct", "mismatch", "updated", "set", "unset", "provided", "verified", "valid", "the", "and", "or", "with", "cannot", "could", "should", "will", "validation",
        "rotated", "refreshed", "issued", "revoked", "created", "deleted", "authentication", "bearer", "basic", "yes",
    };

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> OrdinaryWordLookup = OrdinaryWords.GetAlternateLookup<ReadOnlySpan<char>>();

    private static readonly string[] ConnectionParts = ["server=", "data source=", "host=", "endpoint=", "accountname=", "user id=", "uid=", "username=", "initial catalog=", "database="];

    private static readonly Comparer<SensitiveMatch> ByStart = Comparer<SensitiveMatch>.Create((a, b) => a.Start.CompareTo(b.Start));

    private readonly Dictionary<string, SensitiveKind?>.AlternateLookup<ReadOnlySpan<char>> _byName;
    private readonly IReadOnlyList<(string Suffix, SensitiveKind Kind)> _suffixes;
    private readonly IReadOnlyList<(SensitiveKind Kind, string Name, SafeRegex Regex)> _patterns;
    private readonly IReadOnlyList<SafeRegex> _allowed;

    /// <exception cref="ArgumentException">A pattern is not valid.</exception>
    public SensitiveValueScanner(SensitiveScanOptions? options = null)
    {
        options ??= SensitiveScanOptions.Default;
        var names = new Dictionary<string, SensitiveKind?>(StringComparer.Ordinal);
        foreach (var (name, kind, _) in SensitiveKinds.FieldNames)
        {
            names[name] = kind;
        }

        foreach (var name in options.SecretFields)
        {
            names[Normalize(name)] = SensitiveKinds.CustomSecret;
        }

        foreach (var name in options.PersonalFields)
        {
            names[Normalize(name)] = SensitiveKinds.PersonalId;
        }

        foreach (var name in options.UncheckedFields)
        {
            names[Normalize(name)] = null;
        }

        _byName = names.GetAlternateLookup<ReadOnlySpan<char>>();
        _suffixes = SensitiveKinds.FieldNames.Where(f => f.IsSuffix).OrderByDescending(f => f.Name.Length).Select(f => (f.Name, f.Kind)).ToList();
        _patterns = options.Patterns.Select(p => (p.IsPersonal ? SensitiveKinds.PersonalId : SensitiveKinds.CustomSecret, p.Name, SafeRegex.Create(p.Pattern, ignoreCase: true))).ToList();
        _allowed = options.AllowedValues.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => SafeRegex.Create(p, ignoreCase: true)).ToList();
    }

    /// <summary>Texts that a pattern of the user could not finish checking in time.</summary>
    public long Timeouts => _patterns.Sum(p => p.Regex.Timeouts) + _allowed.Sum(a => a.Timeouts);

    /// <summary>How many of the first <paramref name="maxRecords"/> records contain each kind, to warn before an export (FR-092).</summary>
    public IReadOnlyDictionary<string, int> CountRecords(IEnumerable<LogEntry> entries, int maxRecords = 50_000)
    {
        var counts = new Dictionary<string, int>();
        foreach (var entry in entries.Take(maxRecords))
        {
            foreach (var kind in Scan(entry.RawRecord ?? entry.Body).Select(m => m.Kind.Name).Distinct())
            {
                counts[kind] = counts.GetValueOrDefault(kind) + 1;
            }
        }

        return counts;
    }

    /// <summary>Whether a field holds confidential values because of its name, whatever the value looks like.</summary>
    public SensitiveKind? KindOfField(string name)
    {
        Span<char> buffer = stackalloc char[MaxKeyLength];
        return name.Length <= MaxKeyLength ? KindOf(name, buffer, out _) : null;
    }

    /// <summary>Confidential values in the order of the text. They never overlap, so no value is counted twice.</summary>
    public IReadOnlyList<SensitiveMatch> Scan(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length < 6)
        {
            return [];
        }

        List<(int Priority, SensitiveMatch Match)>? found = null;
        List<(int Start, int End)>? skipped = null;
        ScanFields(text, ref found, ref skipped);
        ScanMarks(text, ref found);
        ScanEmails(text, ref found);
        ScanDigits(text, ref found);
        ScanPatterns(text, ref found);
        return found is null ? [] : Resolve(text, found, skipped);
    }

    /// <summary>Replaces every confidential value.</summary>
    /// <param name="kinds">Only these kinds. Null: all of them.</param>
    public string Hide(string? text, IReadOnlySet<SensitiveKind>? kinds = null)
    {
        var matches = Scan(text);
        if (matches.Count == 0)
        {
            return text ?? string.Empty;
        }

        var result = new StringBuilder(text!.Length);
        var position = 0;
        foreach (var match in matches)
        {
            if (kinds is null || kinds.Contains(match.Kind))
            {
                result.Append(text, position, match.Start - position).Append(Mask);
                position = match.Start + match.Length;
            }
        }

        return result.Append(text, position, text.Length - position).ToString();
    }

    private static string Normalize(string name) => FieldNames.Normalize(name).Replace(".", string.Empty, StringComparison.Ordinal);

    /// <summary>The more exact finding wins where two overlap: a token inside a header is one secret, not two.</summary>
    private List<SensitiveMatch> Resolve(string text, List<(int Priority, SensitiveMatch Match)> found, List<(int Start, int End)>? skipped)
    {
        found.Sort((a, b) => (a.Priority, a.Match.Start).CompareTo((b.Priority, b.Match.Start)));
        var result = new List<SensitiveMatch>(found.Count);
        foreach (var (_, match) in found)
        {
            // The accepted ones stay sorted and never overlap, so only the two neighbours can be in the way.
            var end = match.Start + match.Length;
            var place = result.BinarySearch(match, ByStart);
            place = place < 0 ? ~place : place;
            if ((place > 0 && result[place - 1].Start + result[place - 1].Length > match.Start) || (place < result.Count && result[place].Start < end) ||
                skipped?.Exists(s => match.Start < s.End && s.Start < end) == true ||
                (_allowed.Count > 0 && text.Substring(match.Start, match.Length) is var value && _allowed.Any(a => a.IsMatch(value))))
            {
                continue;
            }

            result.Insert(place, match);
        }

        return result;
    }

    /// <summary><c>name=value</c>, <c>"name": "value"</c> and the same inside an escaped JSON text.</summary>
    private void ScanFields(string text, ref List<(int, SensitiveMatch)>? found, ref List<(int, int)>? skipped)
    {
        Span<char> buffer = stackalloc char[MaxKeyLength];
        var position = 0;
        while (text.AsSpan(position).IndexOfAny(Separators) is >= 0 and var offset)
        {
            var separator = position + offset;
            position = separator + 1;
            var keyEnd = separator;
            while (keyEnd > 0 && text[keyEnd - 1] is ' ' or '"' or '\'' or '\\')
            {
                keyEnd--;
            }

            var keyStart = keyEnd;
            while (keyStart > 0 && keyEnd - keyStart < MaxKeyLength && IsNameCharacter(text[keyStart - 1]))
            {
                keyStart--;
            }

            if (keyEnd - keyStart < 2 || char.IsAsciiDigit(text[keyStart]))
            {
                continue;
            }

            var key = text.AsSpan(keyStart, keyEnd - keyStart);
            var kind = KindOf(key, buffer, out var isUnchecked);
            var isUrl = text[separator] == '=' && keyStart > 0 && text[keyStart - 1] is '?' or '&';
            if (kind is null && !isUnchecked && !(isUrl && IsUrlName(key)))
            {
                continue;
            }

            var (start, length) = ValueAt(text, separator + 1, readLine: kind == SensitiveKinds.Authorization || kind == SensitiveKinds.Session);
            if (length == 0)
            {
                continue;
            }

            position = Math.Max(position, start);
            if (isUnchecked)
            {
                (skipped ??= []).Add((start, start + length));
                continue;
            }

            var value = text.AsSpan(start, length);
            if (kind is null || (isUrl && kind.Group == SensitiveGroup.Credential))
            {
                if (length >= 4 && !IsPlaceholder(value) && (kind is not null || (length >= 8 && value.ContainsAnyInRange('0', '9'))))
                {
                    Add(ref found, 3, SensitiveKinds.UrlParameter, start, length, key.ToString());
                    position = start + length;
                }

                continue;
            }

            if (!IsPlaceholder(value) && Accept(text, keyStart, kind, value) is var (accepted, priority) && accepted is not null)
            {
                Add(ref found, priority, accepted, start, length, key.ToString());
                position = start + length;
            }
        }
    }

    private static (SensitiveKind? Kind, int Priority) Accept(string text, int keyStart, SensitiveKind kind, ReadOnlySpan<char> value)
    {
        if (kind == SensitiveKinds.Password || kind == SensitiveKinds.ApiKey)
        {
            if (IsInConnectionString(text, keyStart))
            {
                return (SensitiveKinds.ConnectionString, 1);
            }

            return (value.Length >= (kind == SensitiveKinds.Password ? 3 : 8) ? kind : null, 4);
        }

        if (kind == SensitiveKinds.ConnectionString)
        {
            // Without a password in it, a connection string is not a secret; one with a password was found by its own field.
            return (null, 0);
        }

        if (kind == SensitiveKinds.AccessToken || kind == SensitiveKinds.RefreshToken)
        {
            return (value.Length >= 8 && value.ContainsAnyInRange('0', '9') && !value.Contains(' ') ? kind : null, 4);
        }

        if (kind == SensitiveKinds.Session)
        {
            return (value.Length >= 8 && value.ContainsAnyInRange('0', '9') ? kind : null, 4);
        }

        if (kind == SensitiveKinds.Authorization)
        {
            var space = value.IndexOf(' ');
            return (space > 0 && value.Length - space > 8 && value[(space + 1)..].IndexOfAny(" ") is < 0 or > 8 && value[..space] is "Bearer" or "bearer" or "Basic" or "basic" or "Digest" or "ApiKey" or "Token" or "AWS4-HMAC-SHA256" or "Negotiate" or "NTLM"
                ? kind : null, 2);
        }

        if (kind == SensitiveKinds.Email)
        {
            // Found by its own shape, so a field with another content is not reported.
            return (null, 0);
        }

        if (kind == SensitiveKinds.Phone)
        {
            return (CountDigits(value) is >= 7 and <= 15 ? kind : null, 7);
        }

        if (kind == SensitiveKinds.Card)
        {
            return (IsCard(value) ? kind : null, 5);
        }

        return (value.Length >= 2 ? kind : null, kind == SensitiveKinds.CustomSecret ? 4 : 8);
    }

    /// <summary>Secrets that are recognised by how they begin, whatever field they are in.</summary>
    private static void ScanMarks(string text, ref List<(int, SensitiveMatch)>? found)
    {
        var position = 0;
        while (position < text.Length && text.AsSpan(position).IndexOfAny(Marks) is >= 0 and var offset)
        {
            var start = position + offset;
            var rest = text.AsSpan(start);
            position = start + 3;
            if (rest.StartsWith("-----BEGIN "))
            {
                var head = rest[..Math.Min(rest.Length, 60)];
                if (head.Contains("PRIVATE KEY-----", StringComparison.Ordinal))
                {
                    var end = rest.IndexOf("-----END ");
                    var length = end < 0 ? rest.Length : Math.Min(rest.Length, end + 9 + Math.Max(0, rest[(end + 9)..].IndexOf("-----")) + 5);
                    Add(ref found, 0, SensitiveKinds.PrivateKey, start, length, null);
                    position = start + length;
                }
            }
            else if (rest.StartsWith("earer ") || rest.StartsWith("asic "))
            {
                var value = start + (rest[0] == 'e' ? 6 : 5);
                var length = LengthOfToken(text, value);
                var token = text.AsSpan(value, length);
                var isCredential = rest[0] == 'e'
                    ? start > 0 && text[start - 1] is 'B' or 'b' && length >= 12 && token.ContainsAnyInRange('0', '9')
                    : start > 0 && text[start - 1] is 'B' or 'b' && IsBasicCredential(token);
                if (isCredential)
                {
                    Add(ref found, 2, SensitiveKinds.Authorization, start - 1, value + length - start + 1, null);
                    position = value + length;
                }
            }
            else if (rest.StartsWith("eyJ"))
            {
                var length = LengthOfToken(text, start);
                if (!IsJoined(text, start) && IsJwt(text.AsSpan(start, length)))
                {
                    Add(ref found, 5, SensitiveKinds.Jwt, start, length, null);
                    position = start + length;
                }
            }
            else if (rest.StartsWith("://"))
            {
                // scheme://user:password@host
                var end = rest[3..].IndexOfAny(" \t\"'/<>\r\n");
                var authority = end < 0 ? rest[3..] : rest.Slice(3, end);
                var at = authority.LastIndexOf('@');
                var colon = at > 0 ? authority[..at].IndexOf(':') : -1;
                if (colon >= 0 && at - colon > 1 && !IsPlaceholder(authority[(colon + 1)..at]))
                {
                    Add(ref found, 1, SensitiveKinds.ConnectionString, start + 3 + colon + 1, at - colon - 1, null);
                }
            }
            else if (!IsJoined(text, start) && LengthOfToken(text, start) is >= 20 and var length)
            {
                Add(ref found, 4, SensitiveKinds.ApiKey, start, length, null);
                position = start + length;
            }
        }
    }

    private static void ScanEmails(string text, ref List<(int, SensitiveMatch)>? found)
    {
        var position = 0;
        while (position < text.Length && text.AsSpan(position).IndexOf('@') is >= 0 and var offset)
        {
            var at = position + offset;
            position = at + 1;
            var start = at;
            while (start > 0 && at - start < 64 && (char.IsAsciiLetterOrDigit(text[start - 1]) || text[start - 1] is '.' or '_' or '%' or '+' or '-'))
            {
                start--;
            }

            var end = at + 1;
            while (end < text.Length && end - at < 254 && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '.' or '-'))
            {
                end++;
            }

            while (end > at + 1 && text[end - 1] is '.' or '-')
            {
                end--;
            }

            var domain = text.AsSpan(at + 1, end - at - 1);
            var top = domain.LastIndexOf('.');
            if (start < at && top > 0 && domain.Length - top is > 2 and < 20 && !domain[(top + 1)..].ContainsAnyExceptInRange('A', 'z') && !IsReservedDomain(domain, domain[(top + 1)..]))
            {
                Add(ref found, 6, SensitiveKinds.Email, start, end - start, null);
            }
        }
    }

    /// <summary>Card numbers, international phone numbers and bank accounts.</summary>
    private static void ScanDigits(string text, ref List<(int, SensitiveMatch)>? found)
    {
        var position = 0;
        while (position < text.Length && text.AsSpan(position).IndexOfAnyInRange('0', '9') is >= 0 and var offset)
        {
            var start = position + offset;
            var end = start;
            var digits = 0;
            // Digits in groups, separated by one space or dash.
            while (end < text.Length && (char.IsAsciiDigit(text[end]) || (text[end] is ' ' or '-' && end + 1 < text.Length && char.IsAsciiDigit(text[end + 1]))))
            {
                digits += char.IsAsciiDigit(text[end]) ? 1 : 0;
                end++;
            }

            position = Math.Max(end, start + 1);
            var isJoined = (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '_' or '.' or '-')) ||
                           (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' || (text[end] is '.' or '-' && end + 1 < text.Length && char.IsAsciiLetterOrDigit(text[end + 1]))));
            if (start > 0 && text[start - 1] == '+' && !(start > 1 && char.IsLetterOrDigit(text[start - 2])))
            {
                while (end < text.Length && (char.IsAsciiDigit(text[end]) || (text[end] is ' ' or '-' or '(' or ')' && text.AsSpan(end + 1, Math.Min(2, text.Length - end - 1)).ContainsAnyInRange('0', '9'))))
                {
                    digits += char.IsAsciiDigit(text[end]) ? 1 : 0;
                    end++;
                }

                position = Math.Max(position, end);
                if (digits is >= 9 and <= 15 && text[start] != '0')
                {
                    Add(ref found, 7, SensitiveKinds.Phone, start - 1, end - start + 1, null);
                }
            }
            else if (digits is >= 14 and <= 19 && !isJoined && IsCard(text.AsSpan(start, end - start)))
            {
                Add(ref found, 5, SensitiveKinds.Card, start, end - start, null);
            }
            else if (start >= 2 && char.IsAsciiLetterUpper(text[start - 1]) && char.IsAsciiLetterUpper(text[start - 2]) && !(start > 2 && char.IsLetterOrDigit(text[start - 3])))
            {
                var last = start;
                while (last < text.Length && char.IsAsciiLetterOrDigit(text[last]) && !char.IsAsciiLetterLower(text[last]))
                {
                    last++;
                }

                if (IsBankAccount(text.AsSpan(start - 2, last - start + 2)))
                {
                    Add(ref found, 8, SensitiveKinds.PersonalId, start - 2, last - start + 2, null);
                    position = Math.Max(position, last);
                }
            }
        }
    }

    private void ScanPatterns(string text, ref List<(int, SensitiveMatch)>? found)
    {
        foreach (var (kind, name, regex) in _patterns)
        {
            var position = 0;
            while (position < text.Length && regex.Match(position == 0 ? text : text[position..]) is { } match)
            {
                var group = match.Groups["value"].Success ? match.Groups["value"] : match.Groups.Count > 1 && match.Groups[1].Success ? match.Groups[1] : match.Groups[0];
                if (group.Length > 0)
                {
                    Add(ref found, 4, kind, position + group.Index, group.Length, name);
                }

                position += Math.Max(match.Index + match.Length, match.Index + 1);
            }
        }
    }

    private static void Add(ref List<(int, SensitiveMatch)>? found, int priority, SensitiveKind kind, int start, int length, string? field) =>
        (found ??= []).Add((priority, new SensitiveMatch(kind, start, length, field)));

    private SensitiveKind? KindOf(ReadOnlySpan<char> name, Span<char> buffer, out bool isUnchecked)
    {
        var length = 0;
        foreach (var c in name)
        {
            if (c is not ('_' or '-' or '.'))
            {
                buffer[length++] = char.ToLowerInvariant(c);
            }
        }

        var key = buffer[..length];
        isUnchecked = false;
        if (_byName.TryGetValue(key, out var kind))
        {
            isUnchecked = kind is null;
            return kind;
        }

        foreach (var (suffix, suffixKind) in _suffixes)
        {
            if (key.EndsWith(suffix, StringComparison.Ordinal))
            {
                return suffixKind;
            }
        }

        return null;
    }

    private static bool IsUrlName(ReadOnlySpan<char> key)
    {
        foreach (var name in SensitiveKinds.UrlNames)
        {
            if (key.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <param name="readLine">The value can contain spaces when it is not quoted.</param>
    private static (int Start, int Length) ValueAt(string text, int position, bool readLine)
    {
        while (position < text.Length && text[position] is ' ' or '\t')
        {
            position++;
        }

        var isEscaped = position < text.Length && text[position] == '\\';
        position += isEscaped ? 1 : 0;
        if (position >= text.Length)
        {
            return (position, 0);
        }

        var quote = text[position] is '"' or '\'' ? text[position] : '\0';
        var start = quote == '\0' ? position : position + 1;
        var limit = Math.Min(text.Length, start + MaxValueLength);
        var end = start;
        while (end < limit)
        {
            var c = text[end];
            if (quote != '\0' ? c == quote : readLine ? c is '\r' or '\n' or '"' or ',' : char.IsWhiteSpace(c) || c is ',' or ';' or '&' or '"' or '\'' or ')' or ']' or '}')
            {
                break;
            }

            end++;
        }

        // The backslash before a closing quote belongs to the quote.
        return (start, Math.Max(0, end - start - (isEscaped && end > start && text[end - 1] == '\\' ? 1 : 0)));
    }

    /// <summary>A masked, missing or templated value, or an ordinary word: "password: incorrect".</summary>
    private static bool IsPlaceholder(ReadOnlySpan<char> value)
    {
        value = value.TrimEnd(".!?");
        return value.Length < 2 || value[0] is '{' or '<' or '%' or '$' or '[' || value.Contains("***", StringComparison.Ordinal) || value.IndexOfAnyExcept(value[0]) < 0 ||
               OrdinaryWordLookup.Contains(value);
    }

    /// <summary>The text around the field consists of parts of a connection string, separated by semicolons.</summary>
    private static bool IsInConnectionString(string text, int position)
    {
        var from = Math.Max(0, position - ConnectionStringReach);
        var after = text.AsSpan(position, Math.Min(ConnectionStringReach, text.Length - position));
        var start = from + text.AsSpan(from, position - from).LastIndexOfAny("\"'\r\n") + 1;
        var length = after.IndexOfAny("\"'\r\n");
        var part = text.AsSpan(start, position + (length < 0 ? after.Length : length) - start);
        if (!part.Contains(';'))
        {
            return false;
        }

        foreach (var name in ConnectionParts)
        {
            if (part.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.';

    private static bool IsJoined(string text, int start) => start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '_' or '-');

    private static int LengthOfToken(string text, int start)
    {
        var end = start;
        while (end < text.Length && end - start < MaxValueLength && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '-' or '_' or '.' or '=' or '+' or '/' or '~'))
        {
            end++;
        }

        while (end > start && text[end - 1] == '.')
        {
            end--;
        }

        return end - start;
    }

    /// <summary>Three parts, and the first one is a readable header that names an algorithm.</summary>
    private static bool IsJwt(ReadOnlySpan<char> token)
    {
        var first = token.IndexOf('.');
        if (first < 10 || token.Count('.') < 2)
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[512];
        return first <= 600 && Base64Url.TryDecodeFromChars(token[..first], buffer, out var written) && buffer[..written].IndexOf("\"alg\""u8) >= 0;
    }

    private static bool IsBasicCredential(ReadOnlySpan<char> token)
    {
        Span<byte> buffer = stackalloc byte[512];
        return token.Length is >= 6 and <= 600 && Convert.TryFromBase64Chars(token, buffer, out var written) && buffer[..written].IndexOf((byte)':') >= 0 &&
               buffer[..written].IndexOfAnyExceptInRange((byte)' ', (byte)'~') < 0;
    }

    private static bool IsReservedDomain(ReadOnlySpan<char> domain, ReadOnlySpan<char> top) =>
        domain.StartsWith("example.", StringComparison.OrdinalIgnoreCase) || domain.Contains(".example.", StringComparison.OrdinalIgnoreCase) ||
        top is "example" or "test" or "invalid" or "local" or "localhost" or "internal" or "png" or "jpg" or "svg" or "gif" or "js" or "css";

    private static int CountDigits(ReadOnlySpan<char> value)
    {
        var count = 0;
        foreach (var c in value)
        {
            if (char.IsAsciiDigit(c))
            {
                count++;
            }
            else if (c is not ('+' or '-' or ' ' or '(' or ')' or '.'))
            {
                return 0;
            }
        }

        return count;
    }

    /// <summary>A number range of a card company with the right length and check digit (ISO/IEC 7812).</summary>
    private static bool IsCard(ReadOnlySpan<char> value)
    {
        Span<int> digits = stackalloc int[20];
        var count = 0;
        foreach (var c in value)
        {
            if (char.IsAsciiDigit(c))
            {
                if (count == 19)
                {
                    return false;
                }

                digits[count++] = c - '0';
            }
        }

        if (count < 14)
        {
            return false;
        }

        var prefix = (digits[0] * 1000) + (digits[1] * 100) + (digits[2] * 10) + digits[3];
        var isKnown = count switch
        {
            14 => prefix / 100 is 30 or 36 or 38,
            15 => prefix / 100 is 34 or 37,
            16 => prefix / 1000 == 4 || prefix / 100 is (>= 51 and <= 55) or 35 or 65 || prefix is (>= 2221 and <= 2720) or 6011 or (>= 6440 and <= 6499),
            _ => false,
        };
        var sum = 0;
        for (var i = 0; i < count; i++)
        {
            var digit = digits[count - 1 - i] * (i % 2 == 0 ? 1 : 2);
            sum += digit > 9 ? digit - 9 : digit;
        }

        return isKnown && sum % 10 == 0;
    }

    /// <summary>An IBAN with a correct check number (ISO 13616).</summary>
    private static bool IsBankAccount(ReadOnlySpan<char> value)
    {
        if (value.Length is < 15 or > 34 || !char.IsAsciiDigit(value[2]) || !char.IsAsciiDigit(value[3]))
        {
            return false;
        }

        var rest = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[(i + 4) % value.Length];
            rest = char.IsAsciiDigit(c) ? ((rest * 10) + c - '0') % 97 : ((rest * 100) + c - 'A' + 10) % 97;
        }

        return rest == 1;
    }
}
