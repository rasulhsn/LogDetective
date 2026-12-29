using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LogDetective.Application.Quality;
using LogDetective.Application.Queries;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Analysis;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;

namespace LogDetective.Desktop.ViewModels.Quality;

public enum QualityScopeKind
{
    SelectedSources = 0,
    AllSources,

    /// <summary>What the Log Explorer shows: the result of a search with its filters.</summary>
    LoadedRecords,

    /// <summary>Records that another page passed on: a selection or the result of an LDQL query.</summary>
    GivenRecords,
    LiveTail,
}

public sealed record QualityScopeOption(QualityScopeKind Kind, string Name, string Help);

public sealed record QualityModeOption(QualityMode Mode, string Name, string Help);

/// <summary>Which records are analyzed and how they are read.</summary>
public sealed partial class QualityScopeViewModel : ObservableObject
{
    private const string AllTimes = "all";
    private const string OwnTimes = "custom";

    private readonly WorkspaceSession _session;
    private readonly ResultsStore _results;
    private readonly TimeProvider _time;
    private IReadOnlyList<LogEntry> _given = [];
    private string _givenName = string.Empty;
    private string? _givenLimitation;

    public QualityScopeViewModel(WorkspaceSession session, ResultsStore results, TimeProvider time)
    {
        _session = session;
        _results = results;
        _time = time;
        selectedMode = Modes[1];
        Refresh();
        session.SourcesChanged += (_, _) => Refresh();
    }

    public IReadOnlyList<QualityModeOption> Modes { get; } =
    [
        new(QualityMode.Quick, "Quick scan", "Reads the first records of each source. Good for a first impression of large logs."),
        new(QualityMode.Full, "Full analysis", "Reads every record. All numbers are exact unless they are marked."),
        new(QualityMode.Sample, "Sample", "Reads every record and analyzes a share of the operations. The same records are chosen in every run."),
    ];

    public IReadOnlyList<TimeRangeOption> TimeRanges { get; } = QueryDefinitionMapper.RelativeRanges.Select(r => new TimeRangeOption(r.Key, r.DisplayName)).ToList();

    [ObservableProperty] private IReadOnlyList<QualityScopeOption> scopes = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLive), nameof(CanChooseMode), nameof(CanChooseTime), nameof(Help), nameof(IsSample), nameof(IsQuick), nameof(IsCustomRange))]
    private QualityScopeOption? selectedScope;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSample), nameof(IsQuick), nameof(Help))]
    private QualityModeOption selectedMode;

    [ObservableProperty] private double samplePercent = 10;
    [ObservableProperty] private int quickRecords = 20_000;

    /// <summary>Names from the last result and the loaded records. Any other name can be typed.</summary>
    [ObservableProperty] private IReadOnlyList<string> services = [];
    [ObservableProperty] private string service = string.Empty;
    [ObservableProperty] private string version = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomRange))]
    private string timeRange = AllTimes;

    [ObservableProperty] private string from = string.Empty;
    [ObservableProperty] private string to = string.Empty;

    public QualityScopeKind Kind => SelectedScope?.Kind ?? QualityScopeKind.SelectedSources;

    public bool IsLive => Kind == QualityScopeKind.LiveTail;

    public bool CanChooseMode => !IsLive;

    public bool CanChooseTime => !IsLive;

    public bool IsSample => CanChooseMode && SelectedMode.Mode == QualityMode.Sample;

    public bool IsQuick => CanChooseMode && SelectedMode.Mode == QualityMode.Quick;

    public bool IsCustomRange => CanChooseTime && TimeRange == OwnTimes;

    public string Help => IsLive ? "Follows the selected sources and brings the result up to date while records arrive." : SelectedMode.Help;

    /// <summary>Names and numbers of the choices as they are now. The choice stays.</summary>
    public void Refresh()
    {
        var kind = SelectedScope?.Kind ?? QualityScopeKind.SelectedSources;
        var options = new List<QualityScopeOption>
        {
            new(QualityScopeKind.SelectedSources, $"Selected sources ({_session.SelectedSources.Count:N0})", "The sources that are ticked in the side panel. They are read directly, without the limit of the Log Explorer."),
            new(QualityScopeKind.AllSources, $"All sources ({AllSources.Count:N0})", "Every enabled source of the workspace"),
            new(QualityScopeKind.LoadedRecords, $"Loaded records ({_results.Entries.Count:N0})", "What the Log Explorer shows now: the result of your search with its filters"),
        };
        if (_given.Count > 0)
        {
            options.Add(new(QualityScopeKind.GivenRecords, $"{_givenName} ({_given.Count:N0})", "Records that you chose on another page"));
        }

        options.Add(new(QualityScopeKind.LiveTail, "Live tail (continuous)", "The last 200 records of each selected source and every new one, with the filters of the Log Explorer"));
        Scopes = options;
        SelectedScope = options.Find(o => o.Kind == kind) ?? options[0];
    }

    public void Select(QualityScopeKind kind) => SelectedScope = Scopes.FirstOrDefault(s => s.Kind == kind) ?? SelectedScope;

    /// <summary>Offers records of another page and chooses them.</summary>
    /// <param name="limitation">Why they are not all records, or null.</param>
    public void Give(IReadOnlyList<LogEntry> records, string name, string? limitation)
    {
        (_given, _givenName, _givenLimitation) = (records, name, limitation);
        Service = Version = string.Empty;
        TimeRange = AllTimes;
        Refresh();
        Select(QualityScopeKind.GivenRecords);
    }

    /// <summary>Forgets what belongs to another workspace.</summary>
    public void Reset()
    {
        _given = [];
        Service = Version = From = To = string.Empty;
        TimeRange = AllTimes;
        Services = [];
        Refresh();
    }

    public IReadOnlyList<LogSource> AllSources => _session.Sources.Where(s => s.Source.IsEnabled).Select(s => s.Source).ToList();

    /// <exception cref="FormatException">Something that was entered cannot be used. The message is meant for the user.</exception>
    public QualityRequest Build(QualityProfile profile)
    {
        var (start, end) = Period();
        var service = Service.Trim() is { Length: > 0 } s ? s : null;
        var version = Version.Trim() is { Length: > 0 } v ? v : null;
        IReadOnlyList<LogEntry>? records = Kind switch { QualityScopeKind.LoadedRecords => _results.Entries.ToArray(), QualityScopeKind.GivenRecords => _given, _ => null };
        if (records is not null && (start ?? end) is not null)
        {
            records = records.Where(r => r.Timestamp is { } t && (start is null || t >= start) && (end is null || t <= end)).ToList();
        }

        if (IsSample && SamplePercent is not (> 0 and <= 100))
        {
            throw new FormatException("Enter a sample from 0.01 to 100 %.");
        }

        if (IsQuick && QuickRecords < 1)
        {
            throw new FormatException("Enter how many records of each source the quick scan reads.");
        }

        var sources = Kind == QualityScopeKind.AllSources ? AllSources : _session.SelectedSources;
        if (records is null && sources.Count == 0)
        {
            throw new FormatException("No source is selected. Open a log file, or tick a source in the side panel.");
        }

        if (records is { Count: 0 })
        {
            throw new FormatException(Kind == QualityScopeKind.LoadedRecords && _results.Entries.Count == 0 ? "No records are loaded. Run a search in the Log Explorer, or choose sources." : "No record fits the chosen period.");
        }

        return new QualityRequest
        {
            Workspace = _session.Workspace, Profile = profile, Description = Describe(service, version, start, end), Records = records,
            RecordsLimitation = Kind switch
            {
                QualityScopeKind.LoadedRecords when _results.Accuracy != ResultAccuracy.ExactLocal => _results.AccuracyReason ?? "The loaded records are not complete.",
                QualityScopeKind.GivenRecords => _givenLimitation,
                _ => null,
            },
            Sources = records is null ? sources : [], Query = new LogQuery { From = start, To = end }, Service = service, Version = version,
            Mode = IsLive ? QualityMode.Continuous : SelectedMode.Mode, SampleShare = SamplePercent / 100, QuickRecords = QuickRecords,
        };
    }

    public static DateTimeOffset? ParseTime(string text, string name) =>
        string.IsNullOrWhiteSpace(text) ? null
        : DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var local) || DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out local) ? new DateTimeOffset(local)
        : throw new FormatException($"'{text}' is not a valid {name}. Use for example 2026-12-04 10:00.");

    private (DateTimeOffset? From, DateTimeOffset? To) Period()
    {
        if (IsLive || TimeRange == AllTimes)
        {
            return (null, null);
        }

        if (QueryDefinitionMapper.ParseRelativeRange(TimeRange) is { } range)
        {
            return (_time.GetUtcNow() - range, null);
        }

        var (start, end) = (ParseTime(From, "start"), ParseTime(To, "end"));
        return start > end ? throw new FormatException("The period ends before it starts.") : (start, end);
    }

    private string Describe(string? service, string? version, DateTimeOffset? start, DateTimeOffset? end)
    {
        var parts = new List<string>
        {
            Kind switch
            {
                QualityScopeKind.AllSources => "All sources",
                QualityScopeKind.LoadedRecords => "Loaded records of the Log Explorer",
                QualityScopeKind.GivenRecords => _givenName,
                QualityScopeKind.LiveTail => "Live tail of " + CountedConverter.Of(_session.SelectedSources.Count, "source"),
                _ => _session.SelectedSources is [var only] ? only.Name : CountedConverter.Of(_session.SelectedSources.Count, "selected source"),
            },
        };
        if (service is not null)
        {
            parts.Add($"service {service}");
        }

        if (version is not null)
        {
            parts.Add($"version {version}");
        }

        if (TimeRange != OwnTimes && TimeRange != AllTimes && !IsLive)
        {
            parts.Add(TimeRanges.First(r => r.Key == TimeRange).DisplayName.ToLowerInvariant());
        }
        else if ((start ?? end) is not null)
        {
            parts.Add(QualityFormat.Period(start, end));
        }

        return string.Join(", ", parts);
    }
}
