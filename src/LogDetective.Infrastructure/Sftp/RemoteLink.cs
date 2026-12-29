using LogDetective.Application.Remote;

namespace LogDetective.Infrastructure.Sftp;

/// <summary>What everything that reads for one source shares.</summary>
internal sealed record RemoteReading(
    string ProfileId, RemoteSessionPool Sessions, ReconnectPolicy Reconnect, RemoteReadOptions Options, RemoteActivity Activity, BandwidthLimiter Limiter,
    TimeProvider Time)
{
    public RemoteBlockCache? Cache { get; init; }
}

/// <summary>One reader's hold on the connection, and the way to get it back when it is lost.</summary>
internal sealed class RemoteLink(RemoteReading reading) : IAsyncDisposable
{
    private RemoteLease? _lease;
    private int _attempt;

    public async Task<T> RunAsync<T>(Func<IRemoteFileSystem, Task<T>> operation, CancellationToken cancellationToken)
    {
        _lease ??= await reading.Sessions.AcquireAsync(reading.ProfileId, cancellationToken);
        return await _lease.RunAsync(operation, cancellationToken);
    }

    /// <summary>
    /// Data arrived, so the next loss of the connection is a new problem. Without this distinction a server that accepts
    /// connections but answers nothing would be asked forever.
    /// </summary>
    public void Progress() => _attempt = 0;

    /// <summary>Connects again with growing pauses. Throws when the attempts are used up or the server must not be used any more.</summary>
    public async Task ReconnectAsync(RemoteException cause, CancellationToken cancellationToken)
    {
        await DropAsync();
        while (true)
        {
            if (reading.Reconnect.DelayBefore(++_attempt) is not { } delay)
            {
                throw new RemoteException(cause.Kind, _attempt == 1 ? cause.Message : $"{cause.Message} Reconnecting was given up after {_attempt - 1} attempt(s).", cause);
            }

            reading.Activity.Reconnecting(_attempt, delay);
            await Task.Delay(delay, reading.Time, cancellationToken);
            try
            {
                _lease = await reading.Sessions.AcquireAsync(reading.ProfileId, cancellationToken);
                return;
            }
            catch (RemoteException ex) when (ex.IsTemporary)
            {
                cause = ex;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _lease, null) is { } lease)
        {
            await lease.DisposeAsync();
        }
    }

    private async Task DropAsync()
    {
        _lease?.MarkBroken();
        await DisposeAsync();
    }
}

/// <summary>
/// Remembers the last bytes that were read, to recognize the same file later. SFTP has no file identifiers, and what servers
/// report instead differs, so the content itself is what counts. One reader writes; others may compare at the same time.
/// </summary>
internal sealed class ContentCheck
{
    private const int Size = 1024;
    private static readonly Tuple<byte[], long> Nothing = Tuple.Create(Array.Empty<byte>(), 0L);
    private volatile Tuple<byte[], long> _state = Nothing;

    public bool IsEmpty => _state.Item1.Length == 0;

    /// <param name="end">Position after the bytes that were read.</param>
    public void Remember(ReadOnlySpan<byte> read, long end)
    {
        var (bytes, last) = _state;
        if (read.Length >= Size)
        {
            bytes = read[^Size..].ToArray();
        }
        else if (last == end - read.Length)
        {
            var kept = Math.Min(bytes.Length, Size - read.Length);
            var next = new byte[kept + read.Length];
            bytes.AsSpan(bytes.Length - kept).CopyTo(next);
            read.CopyTo(next.AsSpan(kept));
            bytes = next;
        }
        else
        {
            bytes = read.ToArray();
        }

        _state = Tuple.Create(bytes, end);
    }

    /// <summary>True when the file has the remembered bytes at the remembered position.</summary>
    public async Task<bool> MatchesAsync(IRemoteFile file, CancellationToken cancellationToken)
    {
        var (bytes, end) = _state;
        var buffer = new byte[bytes.Length];
        return bytes.Length > 0 && await ReadFullyAsync(file, end - bytes.Length, buffer, cancellationToken) == buffer.Length && buffer.AsSpan().SequenceEqual(bytes);
    }

    public static async Task<int> ReadFullyAsync(IRemoteFile file, long offset, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length && await file.ReadAsync(offset + total, buffer[total..], cancellationToken) is var read and > 0)
        {
            total += read;
        }

        return total;
    }
}
