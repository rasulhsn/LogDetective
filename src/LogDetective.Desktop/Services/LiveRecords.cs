using System.Threading.Channels;
using LogDetective.Domain.Logs;

namespace LogDetective.Desktop.Services;

/// <summary>
/// Passes the records of the live tail on to an analysis, as they were read and before masking. A slow listener slows the
/// tail down instead of losing records. Used on the UI thread; only the reader may run elsewhere.
/// </summary>
public sealed class LiveRecords
{
    private const int MaxWaitingBatches = 32;

    private Channel<IReadOnlyList<LogEntry>>? _channel;

    public bool IsWanted => _channel is not null;

    /// <summary>There is one listener at a time; a new one replaces the old one.</summary>
    public ChannelReader<IReadOnlyList<LogEntry>> Listen()
    {
        Complete();
        _channel = Channel.CreateBounded<IReadOnlyList<LogEntry>>(new BoundedChannelOptions(MaxWaitingBatches) { SingleReader = true, SingleWriter = true });
        return _channel.Reader;
    }

    public async ValueTask PublishAsync(IReadOnlyList<LogEntry> entries, CancellationToken cancellationToken)
    {
        if (_channel is { } channel && entries.Count > 0)
        {
            try
            {
                await channel.Writer.WriteAsync(entries, cancellationToken);
            }
            catch (ChannelClosedException)
            {
                // The listener left while this was waiting.
            }
        }
    }

    /// <summary>The tail ended, or nobody listens any more.</summary>
    public void Complete()
    {
        _channel?.Writer.TryComplete();
        _channel = null;
    }
}
