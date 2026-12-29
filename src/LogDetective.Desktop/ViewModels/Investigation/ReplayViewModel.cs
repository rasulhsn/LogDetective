using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Fields;
using LogDetective.Application.Visualization;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Logs;

namespace LogDetective.Desktop.ViewModels.Investigation;

public sealed record ReplaySpeed(double Factor)
{
    public string Text => Factor >= 1 ? $"{Factor:0.#}×" : $"1/{1 / Factor:0}×";
}

/// <summary>State of one service at the replay position.</summary>
public sealed record ServiceState(string Service, string Text, StatusKind Kind);

/// <summary>
/// The incident time machine. It moves a position through recorded events; everything shown is what the logs contained up
/// to that moment.
/// </summary>
public sealed partial class ReplayViewModel : ObservableObject
{
    private const int RecentRecords = 60;
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(50);

    private ReplaySession _session = new([]);
    private RecordClock _clock = RecordClock.Original;
    private readonly LatestResult _loading = new();
    private bool _moving;

    public IReadOnlyList<ReplaySpeed> Speeds { get; } = [new(0.01), new(0.1), new(1), new(5), new(20), new(60), new(300), new(3600)];

    [ObservableProperty] private ReplaySpeed speed = new(20);
    [ObservableProperty] private bool isPlaying;

    /// <summary>True once the user has moved the position; the other views then show only what had happened by then.</summary>
    [ObservableProperty] private bool isActive;

    [ObservableProperty] private DateTimeOffset position;
    [ObservableProperty] private EventTimeline density = EventTimeline.Empty;
    [ObservableProperty] private IReadOnlyList<IncidentMarker> markers = [];
    [ObservableProperty] private IReadOnlyList<ServiceState> services = [];
    [ObservableProperty] private IReadOnlyList<LogEntry> recent = [];
    [ObservableProperty] private string caption = "No records with a timestamp.";
    [ObservableProperty] private LogEntry? selectedEntry;

    /// <summary>Raised after every move with the activity around the position; null when the replay was switched off.</summary>
    public event EventHandler<IReadOnlyList<ServiceActivity>?>? Moved;

    public Task ShowAsync(IReadOnlyList<LogEntry> entries, RecordClock clock)
    {
        _clock = clock;
        IsPlaying = false;
        return _loading.ShowAsync(
            () =>
            {
                var session = new ReplaySession(entries, clock);
                return (Session: session, Density: EventTimelineBuilder.Build(entries, TimelineLane.All[0], 200, int.MaxValue, clock: clock), Markers: session.FindIncidents());
            },
            loaded =>
            {
                IsPlaying = false;
                IsActive = false;
                _session = loaded.Session;
                Density = loaded.Density;
                Markers = loaded.Markers;
                Refresh();
                Moved?.Invoke(this, null);
            });
    }

    /// <summary>How far back a record still counts as current activity. It grows with the length of the recording.</summary>
    private TimeSpan Window => TimeSpan.FromTicks(Math.Clamp((_session.End - _session.Start).Ticks / 60, TimeSpan.TicksPerSecond, TimeSpan.TicksPerMinute * 10));

    partial void OnPositionChanged(DateTimeOffset value)
    {
        if (!_moving && _session.Count > 0)
        {
            _session.Seek(value);
            AfterMove();
        }
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (IsPlaying)
        {
            IsPlaying = false;
        }
        else if (_session.Count > 0)
        {
            if (_session.IsAtEnd)
            {
                _session.Seek(_session.Start);
            }

            IsPlaying = true;
            _ = PlayAsync();
        }
    }

    private async Task PlayAsync()
    {
        var watch = Stopwatch.StartNew();
        while (IsPlaying)
        {
            await Task.Delay(Frame);
            var elapsed = watch.Elapsed;
            watch.Restart();
            if (!IsPlaying)
            {
                return;
            }

            _session.Advance(elapsed * Speed.Factor);
            AfterMove();
            if (_session.IsAtEnd)
            {
                IsPlaying = false;
            }
        }
    }

    [RelayCommand] private void Restart() => Move(s => s.Seek(s.Start));

    [RelayCommand] private void Next() => Move(s => s.Next());

    [RelayCommand] private void Previous() => Move(s => s.Previous());

    [RelayCommand] private void NextError() => Move(s => s.Next(IsError));

    [RelayCommand] private void PreviousError() => Move(s => s.Previous(IsError));

    /// <summary>Shows everything again.</summary>
    [RelayCommand]
    private void SwitchOff()
    {
        IsPlaying = false;
        IsActive = false;
        Moved?.Invoke(this, null);
    }

    public void SeekTo(LogEntry entry)
    {
        if (IsActive && _clock.TimeOf(entry) is { } time)
        {
            Move(s => s.Seek(time));
        }
    }

    private static bool IsError(LogEntry e) => e.Severity is LogSeverity.Error or LogSeverity.Critical;

    private void Move(Action<ReplaySession> move)
    {
        if (_session.Count > 0)
        {
            move(_session);
            AfterMove();
        }
    }

    private void AfterMove()
    {
        IsActive = true;
        Refresh();
        Moved?.Invoke(this, _session.ActivityWithin(Window));
    }

    private void Refresh()
    {
        _moving = true;
        Position = _session.Position;
        _moving = false;
        if (_session.Count == 0)
        {
            Services = [];
            Recent = [];
            Caption = "No records with a timestamp.";
            return;
        }

        Caption = $"{_session.Position.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}   record {_session.Played:N0} of {_session.Count:N0}" +
                  (_session.WithoutTimestamp > 0 ? $"   ({_session.WithoutTimestamp:N0} without a timestamp are left out)" : string.Empty);
        Recent = _session.Recent(RecentRecords).Reverse().ToList();
        Services = _session.ActivityWithin(Window).Select(a => new ServiceState(a.Service,
            a.Records > 0 ? $"{CountedConverter.Of(a.Records, "record")}, {CountedConverter.Of(a.Errors, "error")} in {DurationText.Humanize(Window)}"
            : a.LastSeen is { } seen ? $"no records for {DurationText.Humanize(_session.Position - seen)}" : "not seen yet",
            a.Errors > 0 ? StatusKind.Error : a.Records > 0 ? StatusKind.Success : StatusKind.Neutral)).ToList();
    }
}
