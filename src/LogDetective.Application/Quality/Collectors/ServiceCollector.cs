using LogDetective.Application.Quality.Records;
using LogDetective.Application.Quality.Statistics;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Quality.Collectors;

/// <summary>What was observed of one service.</summary>
public sealed class ObservedService(string name)
{
    public string Name => name;

    /// <summary>The records name the service themselves; otherwise the name is the one of the source.</summary>
    public bool IsNamed { get; internal set; }

    public long Records { get; internal set; }

    /// <summary>Records in a format that Log Detective was not told about. Nothing is known about their content.</summary>
    public long Foreign { get; internal set; }

    internal long Understood => Records - Foreign;

    public DateTimeOffset? First { get; internal set; }

    public DateTimeOffset? Last { get; internal set; }

    internal long[] Levels { get; } = new long[7];

    /// <summary>All records and those of level Error and above, along the time of the service.</summary>
    internal ProgressiveCounts Along { get; } = new();

    internal ProgressiveCounts Errors { get; } = new();

    /// <summary>Records that have a value for each role.</summary>
    internal long[] Roles { get; } = new long[Enum.GetValues<FieldRole>().Length];

    internal long InOperations { get; set; }

    internal long[] RolesInOperations { get; } = new long[Enum.GetValues<FieldRole>().Length];

    public SortedSet<string> Hosts { get; } = new(StringComparer.OrdinalIgnoreCase);

    public SortedSet<string> Versions { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Finest unit of the times, in ticks.</summary>
    internal long Precision { get; set; } = TimeSpan.TicksPerMinute;

    internal long Dated { get; set; }

    internal Dictionary<string, long> TimeFormats { get; } = new(StringComparer.Ordinal);

    /// <summary>The first record of each time format.</summary>
    internal Dictionary<string, LogEntry> TimeExamples { get; } = new(StringComparer.Ordinal);

    internal long WithZone { get; set; }

    internal long WithoutZone { get; set; }

    internal long[] Shapes { get; } = new long[Enum.GetValues<RecordShape>().Length];

    /// <summary>Spellings of each level.</summary>
    internal Dictionary<(LogSeverity Level, string Text), long> LevelTexts { get; } = [];

    internal Dictionary<(LogSeverity Level, string Text), LogEntry> LevelExamples { get; } = [];

    /// <summary>The first record of each shape.</summary>
    internal LogEntry?[] ShapeExamples { get; } = new LogEntry?[Enum.GetValues<RecordShape>().Length];

    /// <summary>Pauses between records in milliseconds.</summary>
    internal SizeHistogram Pauses { get; } = new();

    internal TimeSpan LongestPause { get; set; }

    internal DateTimeOffset? PauseStart { get; set; }

    internal LogEntry? BeforePause { get; set; }

    internal LogEntry? LastEntry { get; set; }
}

public sealed class ServiceCollector : IRecordCollector
{
    private const int MaxServices = 200;
    private const int MaxNames = 50;
    private const int MaxFormats = 20;

    private static readonly long[] Units =
        [TimeSpan.TicksPerMinute, TimeSpan.TicksPerSecond, TimeSpan.TicksPerMillisecond * 100, TimeSpan.TicksPerMillisecond * 10, TimeSpan.TicksPerMillisecond, TimeSpan.TicksPerMicrosecond, 1];

    private readonly Dictionary<string, ObservedService> _services = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ObservedService> Services => _services.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Records whose original text does not say how the time is written.</summary>
    public long WithoutTimeText { get; private set; }

    /// <summary>Times that can be read in two ways.</summary>
    public long AmbiguousTimes { get; private set; }

    /// <summary>Records about messages of a queue or topic.</summary>
    public long Messaging { get; private set; }

    internal ObservedService? Current { get; private set; }

    public void Observe(QualityRecord record)
    {
        if (!_services.TryGetValue(record.Service, out var service))
        {
            var name = _services.Count < MaxServices ? record.Service : RuleTally.Others;
            if (!_services.TryGetValue(name, out service))
            {
                _services[name] = service = new ObservedService(name);
            }
        }

        Current = service;
        var isError = record.IsError ? 1 : 0;
        service.IsNamed |= record[FieldRole.Service] is not null;
        service.Along.Add(service.Records);
        service.Errors.Add(service.Records, isError);
        service.Records++;
        service.Foreign += record.Entry.ParseProblem == ParseProblem.OtherFormat ? 1 : 0;
        service.Levels[(int)record.Level]++;
        service.Shapes[(int)record.Shape]++;
        service.ShapeExamples[(int)record.Shape] ??= record.Entry;
        AddName(service.Hosts, record[FieldRole.Host]);
        AddName(service.Versions, record[FieldRole.Version]);
        if (record.Entry.SeverityText is { Length: > 0 and <= 40 } text)
        {
            var spelling = (record.Level, text.Trim());
            Count(service.LevelTexts, spelling, 40);
            if (service.LevelExamples.Count < 40)
            {
                service.LevelExamples.TryAdd(spelling, record.Entry);
            }
        }

        var isInOperation = record.BelongsToOperation;
        service.InOperations += isInOperation ? 1 : 0;
        Messaging += isInOperation && record.IsMessaging ? 1 : 0;
        AmbiguousTimes += record.Time.IsAmbiguous ? 1 : 0;
        for (var i = 1; i < service.Roles.Length; i++)
        {
            if (record[(FieldRole)i] is not null)
            {
                service.Roles[i]++;
                service.RolesInOperations[i] += isInOperation ? 1 : 0;
            }
        }

        AddTime(service, record);
    }

    private void AddTime(ObservedService service, QualityRecord record)
    {
        if (record.Entry.Timestamp is not { } time)
        {
            return;
        }

        service.Dated++;
        var ticks = time.Ticks;
        while (ticks % service.Precision != 0)
        {
            service.Precision = Units[Array.IndexOf(Units, service.Precision) + 1];
        }

        var written = record.Time;
        if (written.Format is { } format)
        {
            Count(service.TimeFormats, format, MaxFormats);
            if (service.TimeExamples.Count < MaxFormats)
            {
                service.TimeExamples.TryAdd(format, record.Entry);
            }

            service.WithZone += written.HasZone == true ? 1 : 0;
            service.WithoutZone += written.HasZone == false ? 1 : 0;
        }
        else
        {
            WithoutTimeText++;
        }

        service.First = service.First is null || time < service.First ? time : service.First;
        if (service.Last is { } last && time > last)
        {
            var pause = time - last;
            service.Pauses.Add((long)pause.TotalMilliseconds);
            if (pause > service.LongestPause)
            {
                (service.LongestPause, service.PauseStart, service.BeforePause) = (pause, last, service.LastEntry);
            }
        }

        if (service.Last is null || time >= service.Last)
        {
            (service.Last, service.LastEntry) = (time, record.Entry);
        }
    }

    private static void AddName(SortedSet<string> names, string? name)
    {
        if (name is not null && names.Count < MaxNames)
        {
            names.Add(name);
        }
    }

    private static void Count<T>(Dictionary<T, long> counts, T key, int limit)
        where T : notnull
    {
        if (counts.TryGetValue(key, out var known) || counts.Count < limit)
        {
            counts[key] = known + 1;
        }
    }
}
