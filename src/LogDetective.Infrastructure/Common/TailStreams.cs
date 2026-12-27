using System.Runtime.CompilerServices;
using System.Threading.Channels;
using LogDetective.Application.Abstractions;

namespace LogDetective.Infrastructure.Common;

/// <summary>Follows several inputs at once. The queue is bounded, so a slow reader slows the inputs down instead of filling memory.</summary>
internal static class TailStreams
{
    public static async IAsyncEnumerable<TailEvent> MergeAsync(
        IEnumerable<Func<ChannelWriter<TailEvent>, CancellationToken, Task>> inputs, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateBounded<TailEvent>(new BoundedChannelOptions(2048) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tasks = inputs.Select(input => Task.Run(() => input(channel.Writer, stop.Token), stop.Token)).ToArray();
        _ = Task.WhenAll(tasks).ContinueWith(t => channel.Writer.TryComplete(t.Exception?.GetBaseException()), TaskScheduler.Default);
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
            {
                yield return item;
            }
        }
        finally
        {
            await stop.CancelAsync();
        }
    }
}
