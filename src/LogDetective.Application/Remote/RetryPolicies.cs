namespace LogDetective.Application.Remote;

/// <summary>
/// Pauses between attempts to reconnect: doubling, limited, and varied by chance so that many clients do not come back to a
/// restarted server at the same moment.
/// </summary>
public sealed class ReconnectPolicy(ReconnectSettings settings, Random random)
{
    /// <param name="attempt">1 for the first attempt.</param>
    /// <returns>Null when no more attempts are allowed.</returns>
    public TimeSpan? DelayBefore(int attempt)
    {
        if (attempt > settings.MaxAttempts)
        {
            return null;
        }

        var full = Math.Min(settings.MaxDelay.TotalMilliseconds, settings.FirstDelay.TotalMilliseconds * Math.Pow(2, Math.Min(attempt - 1, 30)));
        return TimeSpan.FromMilliseconds(full * (0.5 + (random.NextDouble() / 2)));
    }
}

/// <summary>Asks a quiet server less often: after some empty answers the pause doubles until its limit, and new data resets it.</summary>
public sealed class AdaptivePolling
{
    private const int EmptyAnswersBeforeSlowing = 5;
    private readonly TimeSpan _shortest;
    private readonly TimeSpan _longest;
    private int _empty;

    public AdaptivePolling(TimeSpan shortest, TimeSpan longest) => (_shortest, _longest, Current) = (shortest, longest, shortest);

    public TimeSpan Current { get; private set; }

    public void Report(bool hadData)
    {
        if (hadData)
        {
            (_empty, Current) = (0, _shortest);
        }
        else if (++_empty >= EmptyAnswersBeforeSlowing && Current < _longest)
        {
            Current = TimeSpan.FromMilliseconds(Math.Min(_longest.TotalMilliseconds, Current.TotalMilliseconds * 2));
            _empty = 0;
        }
    }
}

/// <summary>Limits how many bytes pass per second. One limiter is shared by everything that must stay under the same limit.</summary>
public sealed class BandwidthLimiter(long bytesPerSecond, TimeProvider time)
{
    private readonly Lock _lock = new();
    private DateTimeOffset _free = DateTimeOffset.MinValue;

    public long BytesPerSecond => bytesPerSecond;

    /// <summary>Waits until <paramref name="bytes"/> that were just received fit into the limit.</summary>
    public Task ThrottleAsync(int bytes, CancellationToken cancellationToken)
    {
        if (bytesPerSecond <= 0 || bytes <= 0)
        {
            return Task.CompletedTask;
        }

        TimeSpan wait;
        lock (_lock)
        {
            var now = time.GetUtcNow();
            _free = (_free > now ? _free : now) + TimeSpan.FromSeconds((double)bytes / bytesPerSecond);
            wait = _free - now;
        }

        return Task.Delay(wait, time, cancellationToken);
    }
}
