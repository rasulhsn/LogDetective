namespace LogDetective.Domain.Logs;

/// <summary>
/// Maps between source severity text, normalized <see cref="LogSeverity"/> and
/// OpenTelemetry severity numbers (TRACE 1-4, DEBUG 5-8, INFO 9-12, WARN 13-16, ERROR 17-20, FATAL 21-24).
/// </summary>
public static class SeverityMapper
{
    private static readonly Dictionary<string, LogSeverity> TextMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["trace"] = LogSeverity.Trace, ["trc"] = LogSeverity.Trace, ["trce"] = LogSeverity.Trace, ["verbose"] = LogSeverity.Trace,
        ["vrb"] = LogSeverity.Trace, ["finest"] = LogSeverity.Trace, ["finer"] = LogSeverity.Trace,

        ["debug"] = LogSeverity.Debug, ["dbg"] = LogSeverity.Debug, ["dbug"] = LogSeverity.Debug,
        ["fine"] = LogSeverity.Debug,

        ["info"] = LogSeverity.Information, ["information"] = LogSeverity.Information,
        ["inf"] = LogSeverity.Information, ["informational"] = LogSeverity.Information,
        ["notice"] = LogSeverity.Information, ["config"] = LogSeverity.Information,
        ["i"] = LogSeverity.Information,

        ["warn"] = LogSeverity.Warning, ["warning"] = LogSeverity.Warning, ["wrn"] = LogSeverity.Warning,
        ["w"] = LogSeverity.Warning,

        ["error"] = LogSeverity.Error, ["err"] = LogSeverity.Error, ["eror"] = LogSeverity.Error,
        ["fail"] = LogSeverity.Error, ["severe"] = LogSeverity.Error, ["e"] = LogSeverity.Error,

        ["critical"] = LogSeverity.Critical, ["crit"] = LogSeverity.Critical, ["crt"] = LogSeverity.Critical,
        ["fatal"] = LogSeverity.Critical, ["ftl"] = LogSeverity.Critical, ["emergency"] = LogSeverity.Critical,
        ["emerg"] = LogSeverity.Critical, ["alert"] = LogSeverity.Critical, ["panic"] = LogSeverity.Critical,
    };

    public static IReadOnlyCollection<string> KnownSeverityTokens => TextMap.Keys;

    /// <summary>
    /// Text values that map to <paramref name="severity"/>, lower-case. Used to push a severity filter down to a
    /// source that stores severity as text; the result is re-checked locally because sources may use other spellings.
    /// </summary>
    public static IReadOnlyList<string> TokensFor(LogSeverity severity) =>
        TextMap.Where(p => p.Value == severity).Select(p => p.Key.ToLowerInvariant()).Order(StringComparer.Ordinal).ToList();

    public static LogSeverity FromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return LogSeverity.Unknown;
        }

        var trimmed = text.Trim().Trim('[', ']', '<', '>', '(', ')', ':');
        if (TextMap.TryGetValue(trimmed, out var severity))
        {
            return severity;
        }

        // Numeric severities: syslog (0-7) are ambiguous with OTel numbers, so only OTel 1-24 is accepted.
        if (int.TryParse(trimmed, out var number) && number is >= 1 and <= 24)
        {
            return FromNumber(number);
        }

        return LogSeverity.Unknown;
    }

    public static LogSeverity FromNumber(int? number) => number switch
    {
        null or <= 0 => LogSeverity.Unknown,
        <= 4 => LogSeverity.Trace,
        <= 8 => LogSeverity.Debug,
        <= 12 => LogSeverity.Information,
        <= 16 => LogSeverity.Warning,
        <= 20 => LogSeverity.Error,
        _ => LogSeverity.Critical,
    };

    /// <summary>Returns the base OpenTelemetry severity number of a bucket, or null for Unknown.</summary>
    public static int? ToNumber(LogSeverity severity) => severity switch
    {
        LogSeverity.Trace => 1,
        LogSeverity.Debug => 5,
        LogSeverity.Information => 9,
        LogSeverity.Warning => 13,
        LogSeverity.Error => 17,
        LogSeverity.Critical => 21,
        _ => null,
    };

    public static int? NumberFromText(string? text) => ToNumber(FromText(text));
}
