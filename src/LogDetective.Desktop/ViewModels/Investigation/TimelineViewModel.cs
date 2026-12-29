using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Fields;
using LogDetective.Application.Visualization;
using LogDetective.Desktop.Controls.Charts;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Logs;

namespace LogDetective.Desktop.ViewModels.Investigation;

/// <summary>The event timeline, flat or in perspective.</summary>
public sealed partial class TimelineViewModel : ObservableObject
{
    private const int MaxLanes = 14;

    private readonly WorkspaceSession _session;
    private IReadOnlyList<LogEntry> _entries = [];
    private RecordClock _clock = RecordClock.Original;
    private DateTimeOffset? _from;
    private DateTimeOffset? _to;
    private bool _loading;
    private readonly LatestResult _building = new();

    public TimelineViewModel(WorkspaceSession session)
    {
        _session = session;
        session.WorkspaceSwitched += (_, _) => LoadPreferences();
        LoadPreferences();
    }

    public IReadOnlyList<TimelineMetric> Metrics => TimelineMetric.All;

    public IReadOnlyList<TimelineLane> Lanes => TimelineLane.All;

    public IReadOnlyList<int> Resolutions { get; } = [30, 60, 120];

    [ObservableProperty] private TimelineMetric metric = TimelineMetric.All[0];
    [ObservableProperty] private TimelineLane lane = TimelineLane.All[0];
    [ObservableProperty] private int resolution = 60;
    [ObservableProperty] private bool onlyErrors;
    [ObservableProperty] private bool is3D = true;
    [ObservableProperty] private Camera camera = Camera.Default3D;
    [ObservableProperty] private EventTimeline timeline = EventTimeline.Empty;
    [ObservableProperty] private TimelineSelection? selected;
    [ObservableProperty] private string note = string.Empty;

    /// <summary>Records of the selected cell.</summary>
    [ObservableProperty] private IReadOnlyList<LogEntry> cellEntries = [];

    [ObservableProperty] private LogEntry? selectedEntry;

    /// <summary>Completes when the timeline shows the current settings.</summary>
    public Task Updated => _building.Completion;

    public Task ShowAsync(IReadOnlyList<LogEntry> entries, RecordClock clock)
    {
        _entries = entries;
        _clock = clock;
        _from = _to = null;
        return RebuildAsync();
    }

    private Task RebuildAsync()
    {
        var (entries, onlyErrors, lane, resolution, from, to, clock) = (_entries, OnlyErrors, Lane, Resolution, _from, _to, _clock);
        return _building.ShowAsync(
            () => EventTimelineBuilder.Build(onlyErrors ? entries.Where(IsError).ToList() : entries, lane, resolution, MaxLanes, from, to, clock),
            built =>
            {
                Selected = null;
                Timeline = built;
                UpdateNote();
            });
    }

    /// <summary>For changes by the user. A failure reaches the handler for unexpected errors.</summary>
    private async void Rebuild() => await RebuildAsync();

    private void UpdateNote() =>
        Note = (Timeline.HiddenLanes > 0 ? $"The {MaxLanes} busiest rows are shown; {Timeline.HiddenLanes} more are hidden. " : string.Empty) +
               (Timeline.WithoutTimestamp > 0 ? $"{Timeline.WithoutTimestamp:N0} records without a timestamp cannot be shown. " : string.Empty) +
               (Metric.Id == "duration" && Timeline.Totals.All(t => t.Timed == 0) ? "The logs contain no durations." : string.Empty);

    private static bool IsError(LogEntry entry) => entry.Severity is LogSeverity.Error or LogSeverity.Critical;

    partial void OnSelectedChanged(TimelineSelection? value)
    {
        if (value is null || value.Interval >= Timeline.Intervals)
        {
            CellEntries = [];
            return;
        }

        var from = Timeline.TimeAt(value.Interval);
        var name = Timeline.Lanes[value.Lane];
        CellEntries = _entries.Where(e => _clock.TimeOf(e) is { } time && time >= from && time < from + Timeline.Interval && (Lane.Read(e) ?? EventTimelineBuilder.Unknown).Equals(name, StringComparison.OrdinalIgnoreCase))
            .Where(e => !OnlyErrors || IsError(e)).OrderBy(e => _clock.TimeOf(e)).ToList();
    }

    partial void OnMetricChanged(TimelineMetric value) => Save();

    partial void OnLaneChanged(TimelineLane value) => Save();

    partial void OnResolutionChanged(int value) => Rebuild();

    partial void OnOnlyErrorsChanged(bool value) => Rebuild();

    [RelayCommand]
    private void ZoomTo(TimeSpanSelection? range)
    {
        if (range is null || _entries.Count == 0)
        {
            return;
        }

        var first = _entries.Min(_clock.TimeOf);
        var last = _entries.Max(_clock.TimeOf);
        _from = range.From <= first ? null : range.From;
        _to = range.To >= last ? null : range.To;
        Rebuild();
    }

    [RelayCommand]
    private void ResetView()
    {
        Camera = Camera.Default3D;
        _from = _to = null;
        Rebuild();
    }

    private void LoadPreferences()
    {
        _loading = true;
        Metric = TimelineMetric.Find(_session.Current?.View.TimelineMetric);
        Lane = TimelineLane.Find(_session.Current?.View.TimelineLane);
        _loading = false;
    }

    private async void Save()
    {
        if (!_loading)
        {
            Rebuild();
            await _session.UpdateAsync(w => w with { View = w.View with { TimelineMetric = Metric.Id, TimelineLane = Lane.Id } });
        }
    }
}
