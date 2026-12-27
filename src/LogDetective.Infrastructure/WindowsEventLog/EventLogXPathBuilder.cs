using System.Globalization;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;

namespace LogDetective.Infrastructure.WindowsEventLog;

public sealed record EventLogFilter
{
    public IReadOnlyList<int> EventIds { get; init; } = [];

    public IReadOnlyList<string> Providers { get; init; } = [];

    public string? Computer { get; init; }

    /// <summary>"auditSuccess", "auditFailure" or null.</summary>
    public string? Keyword { get; init; }
}

/// <summary>Builds the structured XPath event query (FR-046) from the unified query and the source's event filter.</summary>
public static class EventLogXPathBuilder
{
    private const long AuditSuccess = 0x20000000000000;
    private const long AuditFailure = 0x10000000000000;

    public static string Build(LogQuery query, EventLogFilter filter)
    {
        var system = new List<string>();

        if (query.Severities.Count > 0 && !query.Severities.Contains(LogSeverity.Unknown))
        {
            var levels = query.Severities.SelectMany(LevelsFor).Distinct().Order().ToList();
            system.Add("(" + string.Join(" or ", levels.Select(l => $"Level={l}")) + ")");
        }

        if (query.From is not null || query.To is not null)
        {
            var parts = new List<string>();
            if (query.From is { } from)
            {
                parts.Add($"@SystemTime>='{Format(from)}'");
            }

            if (query.To is { } to)
            {
                parts.Add($"@SystemTime<='{Format(to)}'");
            }

            system.Add($"TimeCreated[{string.Join(" and ", parts)}]");
        }

        if (filter.EventIds.Count > 0)
        {
            system.Add("(" + string.Join(" or ", filter.EventIds.Select(id => $"EventID={id.ToString(CultureInfo.InvariantCulture)}")) + ")");
        }

        if (filter.Providers.Count > 0)
        {
            system.Add("Provider[" + string.Join(" or ", filter.Providers.Select(p => $"@Name='{p}'")) + "]");
        }

        if (!string.IsNullOrWhiteSpace(filter.Computer))
        {
            system.Add($"Computer='{filter.Computer}'");
        }

        switch (filter.Keyword)
        {
            case "auditSuccess":
                system.Add($"band(Keywords,{AuditSuccess.ToString(CultureInfo.InvariantCulture)})");
                break;
            case "auditFailure":
                system.Add($"band(Keywords,{AuditFailure.ToString(CultureInfo.InvariantCulture)})");
                break;
        }

        return system.Count == 0 ? "*" : $"*[System[{string.Join(" and ", system)}]]";
    }

    /// <summary>Event levels: 1 Critical, 2 Error, 3 Warning, 4 Information (0 = LogAlways), 5 Verbose.</summary>
    public static IEnumerable<int> LevelsFor(LogSeverity severity) => severity switch
    {
        LogSeverity.Critical => [1],
        LogSeverity.Error => [2],
        LogSeverity.Warning => [3],
        LogSeverity.Information => [0, 4],
        LogSeverity.Debug or LogSeverity.Trace => [5],
        _ => [],
    };

    public static int? SeverityNumberFor(byte? level) => level switch
    {
        1 => SeverityMapper.ToNumber(LogSeverity.Critical),
        2 => SeverityMapper.ToNumber(LogSeverity.Error),
        3 => SeverityMapper.ToNumber(LogSeverity.Warning),
        0 or 4 => SeverityMapper.ToNumber(LogSeverity.Information),
        5 => SeverityMapper.ToNumber(LogSeverity.Debug),
        _ => null,
    };

    /// <summary>Names used inside XPath string literals must not contain quotes.</summary>
    public static bool IsSafeLiteral(string value) => !value.Contains('\'') && !value.Contains('"') && !value.Contains(']');

    private static string Format(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
