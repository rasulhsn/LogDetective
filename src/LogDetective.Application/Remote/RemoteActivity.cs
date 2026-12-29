using System.Collections.Concurrent;

namespace LogDetective.Application.Remote;

public enum RemoteState
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Reading = 3,
    Live = 4,
    Paused = 5,
    Reconnecting = 6,
    Failed = 7,
}

/// <summary>What a remote source is doing at one moment.</summary>
/// <param name="BytesPerSecond">Average of the last seconds.</param>
/// <param name="ActiveFiles">Files being read or followed.</param>
/// <param name="Warnings">Why the data may be incomplete, newest last.</param>
public sealed record RemoteActivitySnapshot(
    RemoteState State, string? Connection, string? Path, int ActiveFiles, long Bytes, double BytesPerSecond, long? TotalBytes, DateTimeOffset? LastRead,
    DateTimeOffset? LastRefresh, int ReconnectAttempt, DateTimeOffset? NextAttempt, string? Error, IReadOnlyList<string> Warnings);

/// <summary>Collects what the reading and following of one source do. All members can be called from any thread.</summary>
public sealed class RemoteActivity(TimeProvider time)
{
    private const int MaxWarnings = 50;
    private const int RateSeconds = 5;
    private readonly Lock _lock = new();
    private readonly long[] _rate = new long[RateSeconds + 1];
    private readonly List<string> _warnings = [];
    private long _rateSecond;
    private RemoteState _state;
    private string? _connection;
    private string? _path;
    private string? _error;
    private int _active;
    private long _bytes;
    private long? _total;
    private DateTimeOffset? _lastRead;
    private DateTimeOffset? _lastRefresh;
    private int _attempt;
    private DateTimeOffset? _nextAttempt;
    private bool _paused;

    /// <summary>Starts a new operation; what earlier ones counted is forgotten.</summary>
    public void Begin(string connection)
    {
        lock (_lock)
        {
            (_state, _connection, _path, _error, _active, _bytes, _total) = (RemoteState.Connecting, connection, null, null, 0, 0, null);
            (_attempt, _nextAttempt, _paused) = (0, null, false);
            _warnings.Clear();
            Array.Clear(_rate);
        }
    }

    public void SetState(RemoteState state, string? path = null)
    {
        lock (_lock)
        {
            (_state, _path, _attempt, _nextAttempt, _error) = (state, path ?? _path, 0, null, null);
        }
    }

    public void SetPaused(bool paused)
    {
        lock (_lock)
        {
            _paused = paused;
        }
    }

    public void Expect(long totalBytes)
    {
        lock (_lock)
        {
            _total = totalBytes;
        }
    }

    public void FileOpened(string path)
    {
        lock (_lock)
        {
            (_active, _path) = (_active + 1, path);
        }
    }

    public void FileClosed()
    {
        lock (_lock)
        {
            _active = Math.Max(0, _active - 1);
        }
    }

    public void Received(int bytes)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            AdvanceRate(now);
            _rate[_rateSecond % _rate.Length] += bytes;
            (_bytes, _lastRead, _lastRefresh) = (_bytes + bytes, now, now);
        }
    }

    /// <summary>The server answered, with or without new data.</summary>
    public void Refreshed()
    {
        lock (_lock)
        {
            _lastRefresh = time.GetUtcNow();
        }
    }

    public void Reconnecting(int attempt, TimeSpan delay)
    {
        lock (_lock)
        {
            (_state, _attempt, _nextAttempt) = (RemoteState.Reconnecting, attempt, time.GetUtcNow() + delay);
        }
    }

    public void Failed(string error)
    {
        lock (_lock)
        {
            (_state, _error, _nextAttempt) = (RemoteState.Failed, error, null);
        }
    }

    public void Finished()
    {
        lock (_lock)
        {
            if (_state != RemoteState.Failed)
            {
                (_state, _nextAttempt) = (RemoteState.Disconnected, null);
            }

            (_active, _paused) = (0, false);
        }
    }

    public void Warn(string warning)
    {
        lock (_lock)
        {
            if (!_warnings.Contains(warning))
            {
                if (_warnings.Count == MaxWarnings)
                {
                    _warnings.RemoveAt(0);
                }

                _warnings.Add(warning);
            }
        }
    }

    public RemoteActivitySnapshot Snapshot()
    {
        lock (_lock)
        {
            AdvanceRate(time.GetUtcNow());
            // The current second is not over yet, so it does not count.
            var rate = (_rate.Sum() - _rate[_rateSecond % _rate.Length]) / (double)RateSeconds;
            var state = _paused && _state == RemoteState.Live ? RemoteState.Paused : _state;
            return new RemoteActivitySnapshot(
                state, _connection, _path, _active, _bytes, rate, _total, _lastRead, _lastRefresh, _attempt, _nextAttempt, _error, [.. _warnings]);
        }
    }

    private void AdvanceRate(DateTimeOffset now)
    {
        var second = now.ToUnixTimeSeconds();
        for (var i = Math.Max(_rateSecond + 1, second - _rate.Length + 1); i <= second; i++)
        {
            _rate[i % _rate.Length] = 0;
        }

        _rateSecond = Math.Max(_rateSecond, second);
    }
}

/// <summary>The activity of every remote source, for the pages that show it.</summary>
public sealed class RemoteActivityMonitor(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, RemoteActivity> _activities = new(StringComparer.Ordinal);

    public RemoteActivity For(string sourceId) => _activities.GetOrAdd(sourceId, _ => new RemoteActivity(time));

    public RemoteActivity? Find(string sourceId) => _activities.GetValueOrDefault(sourceId);
}
