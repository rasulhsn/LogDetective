using LogDetective.Domain.Logs;

namespace LogDetective.Application.Quality;

/// <summary>
/// An analysis that receives its records step by step, for example from a live tail. What it keeps has the same limits as
/// any other analysis, so it can run for as long as the tail does.
/// </summary>
public sealed class QualitySession
{
    private readonly Lock _lock = new();
    private readonly QualityPass _pass;
    private readonly Func<QualityPass, long, bool, CancellationToken, QualityAnalysis> _conclude;
    private readonly QualityOptions _options;
    private readonly TimeProvider _time;
    private readonly DateTimeOffset _started;
    private long _read;

    internal QualitySession(QualityPass pass, Func<QualityPass, long, bool, CancellationToken, QualityAnalysis> conclude, QualityOptions options, TimeProvider time)
    {
        _pass = pass;
        _conclude = conclude;
        _options = options;
        _time = time;
        _started = time.GetUtcNow();
    }

    /// <summary>Can be called while <see cref="Current"/> runs on another thread; one waits for the other.</summary>
    public void Add(IReadOnlyList<LogEntry> entries, CancellationToken cancellationToken = default)
    {
        foreach (var part in entries.Chunk(_options.BatchSize))
        {
            var batch = _pass.Examine(part, cancellationToken);
            lock (_lock)
            {
                _read += part.Length;
                _pass.Add(batch);
            }
        }
    }

    /// <summary>The result about all records so far.</summary>
    /// <param name="withOperations">False leaves out the checks that compare whole operations. They take the most time.</param>
    public QualityAnalysis Current(bool withOperations, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return _conclude(_pass, _read, withOperations, cancellationToken) with { StartedAt = _started, Duration = _time.GetUtcNow() - _started };
        }
    }
}
