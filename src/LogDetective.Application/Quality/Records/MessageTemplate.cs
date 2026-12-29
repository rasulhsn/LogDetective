using LogDetective.Application.Detection;
using LogDetective.Application.Quality.Statistics;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Quality.Records;

/// <summary>Records whose messages differ only in their values, with the counts that the rules need.</summary>
public sealed class MessageTemplate
{
    private readonly string? _name;
    private readonly LogTemplate? _mined;

    internal MessageTemplate(string name, LogEntry example) => (_name, Example) = (name, example);

    internal MessageTemplate(LogTemplate mined) => (_mined, Example) = (mined, mined.Example);

    public string Text => _name ?? _mined!.Text;

    /// <summary>The application wrote the template itself; otherwise it was derived from similar messages.</summary>
    public bool IsNamed => _name is not null;

    /// <summary>The message contains values that change.</summary>
    public bool HasValues => _name?.Contains('{') ?? _mined!.Text.Contains(TemplateMiner.Wildcard, StringComparison.Ordinal);

    internal LogEntry Example { get; }

    public long Count { get; internal set; }

    public long Bytes { get; internal set; }

    /// <summary>Records by <see cref="LogSeverity"/>.</summary>
    internal long[] Levels { get; } = new long[7];

    internal Dictionary<string, long> Services { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Records that carry their own fields besides the usual ones.</summary>
    internal long WithFields { get; set; }

    internal long Minute { get; set; }

    internal long InMinute { get; set; }

    internal long BusiestMinute { get; set; }

    internal HashSet<string> EventIds { get; } = new(StringComparer.Ordinal);

    internal DistinctCounter Minutes { get; } = new();
}
