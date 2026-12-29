using System.Globalization;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Fields;

/// <summary>
/// How long the operation described by a record took. Read only from fields whose unit is certain, so a bare
/// <c>duration: 35</c> yields nothing: guessing its unit would present an invented number as a measurement.
/// </summary>
public readonly record struct SpanTiming(DateTimeOffset? Start, TimeSpan Duration)
{
    private static readonly (string Key, double Milliseconds)[] NumericFields =
    [
        ("duration_ms", 1), ("elapsed_ms", 1), ("elapsed_milliseconds", 1), ("duration_milliseconds", 1),
        ("latency_ms", 1), ("response_time_ms", 1), ("took_ms", 1),
        ("duration_ns", 1e-6), ("duration_nano", 1e-6), ("duration_us", 1e-3), ("duration_micros", 1e-3),
        ("duration_s", 1000), ("duration_seconds", 1000), ("elapsed_seconds", 1000),
    ];

    private static readonly string[] TextFields = ["duration", "elapsed", "latency", "took"];

    public static SpanTiming? TryRead(LogEntry entry)
    {
        if (entry.Attributes.Count == 0)
        {
            return null;
        }

        if (Epoch(entry, "start_time_unix_nano") is { } start && Epoch(entry, "end_time_unix_nano") is { } end && end >= start)
        {
            return new SpanTiming(start, end - start);
        }

        foreach (var (key, factor) in NumericFields)
        {
            if (Number(FieldPath.Member(entry.Attributes, key)) is { } value && value >= 0 && value * factor < TimeSpan.MaxValue.TotalMilliseconds)
            {
                return new SpanTiming(null, TimeSpan.FromMilliseconds(value * factor));
            }
        }

        foreach (var key in TextFields)
        {
            if (FieldPath.Member(entry.Attributes, key) is string text && DurationText.TryParse(text, out var duration))
            {
                return new SpanTiming(null, duration);
            }
        }

        return null;
    }

    /// <summary>The record states an end before its start, or a duration below zero.</summary>
    public static bool IsNegative(LogEntry entry) => entry.Attributes.Count > 0 &&
        ((Epoch(entry, "start_time_unix_nano") is { } start && Epoch(entry, "end_time_unix_nano") is { } end && end < start) ||
         NumericFields.Any(f => Number(FieldPath.Member(entry.Attributes, f.Key)) < 0));

    private static DateTimeOffset? Epoch(LogEntry entry, string key) =>
        FieldPath.Member(entry.Attributes, key) switch
        {
            long l when l > 0 => DateTimeOffset.UnixEpoch.AddTicks(l / 100),
            string s when long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var l) && l > 0 => DateTimeOffset.UnixEpoch.AddTicks(l / 100),
            _ => null,
        };

    private static double? Number(object? value) => value switch
    {
        long l => l,
        int i => i,
        double d when double.IsFinite(d) => d,
        decimal m => (double)m,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) => d,
        _ => null,
    };
}

/// <summary>Durations with an explicit unit: <c>500ms</c>, <c>1.5s</c>, <c>5m</c>, <c>00:00:01.250</c>.</summary>
public static class DurationText
{
    public static readonly IReadOnlyList<(string Suffix, double Milliseconds)> Units =
    [
        ("ms", 1), ("us", 1e-3), ("µs", 1e-3), ("ns", 1e-6), ("s", 1000), ("m", 60_000), ("h", 3_600_000), ("d", 86_400_000),
    ];

    public static bool TryParse(string? text, out TimeSpan value)
    {
        value = default;
        var trimmed = text?.Trim() ?? string.Empty;
        foreach (var (suffix, milliseconds) in Units)
        {
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(trimmed[..^suffix.Length], NumberStyles.AllowDecimalPoint | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var number) &&
                number * milliseconds < TimeSpan.MaxValue.TotalMilliseconds)
            {
                value = TimeSpan.FromTicks((long)Math.Round(number * milliseconds * TimeSpan.TicksPerMillisecond));
                return true;
            }
        }

        return trimmed.Contains(':') && TimeSpan.TryParse(trimmed, CultureInfo.InvariantCulture, out value) && value >= TimeSpan.Zero;
    }

    /// <summary>Like <see cref="TryParse"/>, with an optional sign: <c>-850ms</c>, <c>+2.4s</c>.</summary>
    public static bool TryParseSigned(string? text, out TimeSpan value)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        var isNegative = trimmed.StartsWith('-') || trimmed.StartsWith('−');
        if (!TryParse(isNegative || trimmed.StartsWith('+') ? trimmed[1..] : trimmed, out value))
        {
            return false;
        }

        value = isNegative ? -value : value;
        return true;
    }

    /// <summary>A short form with a sign: <c>+1.25 s</c>, <c>−850 ms</c>.</summary>
    public static string HumanizeSigned(TimeSpan value) => value == TimeSpan.Zero ? "0 ms" : (value < TimeSpan.Zero ? "−" : "+") + Humanize(value.Duration());

    /// <summary>The shortest exact form LDQL can read back, such as <c>90s</c> or <c>1500ms</c>.</summary>
    public static string Format(TimeSpan value)
    {
        foreach (var (suffix, ticks) in new[]
                 {
                     ("d", TimeSpan.TicksPerDay), ("h", TimeSpan.TicksPerHour), ("m", TimeSpan.TicksPerMinute),
                     ("s", TimeSpan.TicksPerSecond), ("ms", TimeSpan.TicksPerMillisecond),
                 })
        {
            if (value.Ticks != 0 && value.Ticks % ticks == 0)
            {
                return (value.Ticks / ticks).ToString(CultureInfo.InvariantCulture) + suffix;
            }
        }

        return (value.Ticks / (double)TimeSpan.TicksPerMillisecond).ToString("0.####", CultureInfo.InvariantCulture) + "ms";
    }

    /// <summary>A short form for people: <c>350 ms</c>, <c>1.25 s</c>, <c>3m 20s</c>.</summary>
    public static string Humanize(TimeSpan value) => value switch
    {
        { TotalMilliseconds: < 1 } => value == TimeSpan.Zero ? "0 ms" : $"{value.TotalMicroseconds.ToString("0.#", CultureInfo.InvariantCulture)} µs",
        { TotalSeconds: < 1 } => $"{value.TotalMilliseconds.ToString("0.#", CultureInfo.InvariantCulture)} ms",
        { TotalMinutes: < 1 } => $"{value.TotalSeconds.ToString("0.##", CultureInfo.InvariantCulture)} s",
        _ => Parts(value),
    };

    /// <summary>Two units, rounded: 3:59:59.9 is 4 hours and not 3 hours and 59 minutes.</summary>
    private static string Parts(TimeSpan value)
    {
        var rounded = value.TotalHours < 1 ? Round(TimeSpan.TicksPerSecond) : value.TotalDays < 1 ? Round(TimeSpan.TicksPerMinute) : Round(TimeSpan.TicksPerHour);
        return rounded switch
        {
            { TotalHours: < 1 } => $"{rounded.Minutes}m {rounded.Seconds}s",
            { TotalDays: < 1 } => $"{rounded.Hours}h {rounded.Minutes}m",
            _ => $"{(int)rounded.TotalDays}d {rounded.Hours}h",
        };

        TimeSpan Round(long unit) => new((value.Ticks + (unit / 2)) / unit * unit);
    }
}
