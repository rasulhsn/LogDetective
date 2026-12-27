using System.Diagnostics;
using System.Threading.Channels;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Sources;

namespace LogDetective.Desktop.Services;

/// <summary>
/// Runs a query on worker threads and hands the results to the caller's thread in batches. The bounded channel slows
/// the query down when the window cannot keep up.
/// </summary>
public sealed class LdqlRunner(LdqlEngine engine, SettingsState settings)
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(200);

    public LdqlLimits Limits => new()
    {
        MaxRows = settings.Current.MaxResults,
        Timeout = settings.Current.QueryTimeoutSeconds > 0 ? TimeSpan.FromSeconds(settings.Current.QueryTimeoutSeconds) : null,
    };

    /// <summary>Runs a query over records that are already loaded.</summary>
    /// <exception cref="LdqlException">The query has errors.</exception>
    public Task<LdqlResult> EvaluateAsync(string text, IReadOnlyCollection<LogEntry> entries, IReadOnlyList<LogSource> sources, CancellationToken cancellationToken) =>
        Task.Run(() => engine.Evaluate(text, entries, sources, Limits, cancellationToken), cancellationToken);

    /// <exception cref="LdqlException">The query has errors.</exception>
    /// <exception cref="OperationCanceledException">Rows delivered before that stay with the caller.</exception>
    public async Task<LdqlReport> RunAsync(
        string text, IReadOnlyList<LogSource> sources, Action<LdqlPlan> started, Action<IReadOnlyCollection<LdqlRow>> rows, Action<LdqlProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = linked.Token;
        var limits = Limits;
        var channel = Channel.CreateBounded<LdqlEvent>(new BoundedChannelOptions(64) { SingleReader = true, SingleWriter = true });
        var producer = Task.Run(async () =>
        {
            try
            {
                await foreach (var e in engine.ExecuteAsync(text, sources, limits, token))
                {
                    await channel.Writer.WriteAsync(e, token);
                }

                channel.Writer.Complete();
            }
            catch (Exception ex)
            {
                channel.Writer.Complete(ex);
            }
        }, CancellationToken.None);

        LdqlReport? report = null;
        var waiting = new List<LdqlRow>();
        var sinceFlush = Stopwatch.StartNew();
        var flushed = false;
        try
        {
            await foreach (var e in channel.Reader.ReadAllAsync(CancellationToken.None))
            {
                switch (e)
                {
                    case LdqlStarted s:
                        started(s.Plan);
                        break;
                    case LdqlRows r:
                        waiting.AddRange(r.Rows);
                        break;
                    case LdqlProgress p:
                        progress?.Invoke(p);
                        break;
                    case LdqlCompleted c:
                        report = c.Report;
                        break;
                }

                // The first rows appear at once; later ones in batches that grow with the interval.
                if (waiting.Count > 0 && (!flushed || sinceFlush.Elapsed >= FlushInterval))
                {
                    Flush();
                    await UiDispatcher.YieldAsync();
                }
            }
        }
        finally
        {
            Flush();
            await linked.CancelAsync();
            await producer;
        }

        return report ?? throw new InvalidOperationException("The query ended without a report.");

        void Flush()
        {
            rows(waiting);
            waiting.Clear();
            sinceFlush.Restart();
            flushed = true;
        }
    }
}
