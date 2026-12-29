using System.Text.RegularExpressions;
using LogDetective.Application.Common;
using LogDetective.Application.Fields;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Masking;

public sealed record MaskingRule(string Id, string Name);

/// <summary>
/// Replaces sensitive values before records leave the engines. Applied where results are delivered, so views,
/// visualizations, reports and exports all receive the same masked data; searching still uses the original values.
/// </summary>
public sealed partial class SensitiveDataMasker
{
    public const string Mask = "***";

    private static readonly HashSet<SensitiveKind> SessionKinds =
        [SensitiveKinds.Session, SensitiveKinds.Authorization, SensitiveKinds.UrlParameter, SensitiveKinds.ConnectionString, SensitiveKinds.ApiKey];

    private static readonly HashSet<SensitiveKind> PersonalKinds = [SensitiveKinds.Phone, SensitiveKinds.PersonalId];

    private static readonly (MaskingRule Rule, Func<string, string> Apply)[] BuiltIn =
    [
        (new("secrets", "Passwords, tokens, API keys and connection strings"), SensitiveDataDetector.Mask),
        (new("email", "E-mail addresses"), text => EmailRegex().Replace(text, Mask + "@" + Mask)),
        (new("card", "Payment card numbers"), text => SensitiveDataDetector.MaskCardNumbers(text, Mask)),
        (new("private-key", "Private keys and AWS access keys"), text => KeyRegex().Replace(text, Mask)),
        (new("session", "Session IDs, cookies, authorization headers and secrets in URLs"), text => SensitiveValueScanner.Default.Hide(text, SessionKinds)),
        (new("personal", "Phone numbers and personal identifiers"), text => SensitiveValueScanner.Default.Hide(text, PersonalKinds)),
    ];

    private volatile Compiled _compiled = Compile(new MaskingOptions());

    public static IReadOnlyList<MaskingRule> BuiltInRules { get; } = BuiltIn.Select(r => r.Rule).ToList();

    public bool IsEnabled => _compiled.IsEnabled;

    /// <summary>
    /// A masker with the user's fields and patterns that always hides everything it knows, for results that must not hold
    /// a secret whatever the setting is.
    /// </summary>
    public SensitiveDataMasker AlwaysOn()
    {
        var result = new SensitiveDataMasker();
        result.Configure(_compiled.Options with { IsEnabled = true, DisabledRules = [] });
        return result;
    }

    /// <summary>Applies new preferences. Invalid custom patterns are rejected.</summary>
    /// <exception cref="ArgumentException">A custom pattern is not valid.</exception>
    public void Configure(MaskingOptions options) => _compiled = Compile(options);

    public string? Apply(string? text)
    {
        var compiled = _compiled;
        return compiled.IsEnabled && !string.IsNullOrEmpty(text) ? compiled.MaskText(text) : text;
    }

    /// <summary>Masks a query result value of any type.</summary>
    public object? ApplyToValue(object? value, string? fieldName = null)
    {
        var compiled = _compiled;
        return compiled.IsEnabled ? compiled.MaskValue(value, fieldName) : value;
    }

    public LogEntry Apply(LogEntry entry)
    {
        var c = _compiled;
        if (!c.IsEnabled)
        {
            return entry;
        }

        return entry with
        {
            Body = c.MaskText(entry.Body),
            RawRecord = MaskOptional(entry.RawRecord),
            ExceptionMessage = MaskOptional(entry.ExceptionMessage),
            StackTrace = MaskOptional(entry.StackTrace),
            CorrelationId = MaskOptional(entry.CorrelationId),
            Attributes = c.MaskMap(entry.Attributes),
            Resource = c.MaskMap(entry.Resource),
        };

        string? MaskOptional(string? text) => text is null ? null : c.MaskText(text);
    }

    private static Compiled Compile(MaskingOptions options) => new(
        options,
        BuiltIn.Where(r => !options.DisabledRules.Contains(r.Rule.Id)).Select(r => r.Apply).ToList(),
        options.CustomRules.Select(r => SafeRegex.Create(r.Pattern, ignoreCase: true)).ToList(),
        BuildFieldPattern(options.SensitiveFields),
        options.SensitiveFields.ToHashSet(FieldNameComparer.Instance));

    /// <summary>Matches <c>"field": "value"</c> and <c>field=value</c> inside raw text.</summary>
    private static Regex? BuildFieldPattern(IReadOnlyList<string> fields)
    {
        var names = fields.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Regex.Escape(f.Trim()).Replace("_", "[_-]?", StringComparison.Ordinal)).ToList();
        return names.Count == 0
            ? null
            : new Regex($@"(?<key>\b(?:{string.Join('|', names)})""?\s*[:=]\s*)(?:""(?:[^""\\]|\\.)*""|[^\s,;&}}\]""]+)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    private sealed record Compiled(
        MaskingOptions Options, IReadOnlyList<Func<string, string>> BuiltIn, IReadOnlyList<SafeRegex> Custom, Regex? Fields, HashSet<string> SensitiveFields)
    {
        public bool IsEnabled => Options.IsEnabled;

        private readonly bool _hidesSessions = !Options.DisabledRules.Contains("session");
        private readonly bool _hidesPersons = !Options.DisabledRules.Contains("personal");

        /// <summary>A field on its own does not show the name that makes its value confidential.</summary>
        private bool IsHidden(string name) => SensitiveFields.Contains(name) ||
            ((_hidesSessions || _hidesPersons) && SensitiveValueScanner.Default.KindOfField(name) is { } kind && ((_hidesSessions && SessionKinds.Contains(kind)) || (_hidesPersons && PersonalKinds.Contains(kind))));

        public string MaskText(string text)
        {
            foreach (var rule in BuiltIn)
            {
                text = rule(text);
            }

            foreach (var rule in Custom)
            {
                text = rule.Replace(text, Mask);
            }

            return Fields?.Replace(text, m => m.Groups["key"].Value + (m.Value.EndsWith('"') ? $"\"{Mask}\"" : Mask)) ?? text;
        }

        public object? MaskValue(object? value, string? name) => value switch
        {
            null => null,
            _ when name is not null && IsHidden(name) => Mask,
            string text => MaskText(text),
            IReadOnlyDictionary<string, object?> map => MaskMap(map),
            IReadOnlyList<object?> list => list.Select(v => MaskValue(v, null)).ToList(),
            _ => value,
        };

        public IReadOnlyDictionary<string, object?> MaskMap(IReadOnlyDictionary<string, object?> map) =>
            map.Count == 0 ? map : map.ToDictionary(p => p.Key, p => MaskValue(p.Value, p.Key), StringComparer.Ordinal);
    }

    [GeneratedRegex(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z ]*PRIVATE KEY-----|\z)|\bAKIA[0-9A-Z]{16}\b")]
    private static partial Regex KeyRegex();
}
