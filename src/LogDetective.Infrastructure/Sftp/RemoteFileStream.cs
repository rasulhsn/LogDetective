using LogDetective.Application.Remote;

namespace LogDetective.Infrastructure.Sftp;

/// <summary>
/// A remote file as a stream that can start anywhere and survives interruptions: after a lost connection it opens the file
/// again, makes sure that it is still the same one, and goes on where it stopped. It ends where the file ended when it was
/// opened, so a file that is being written does not keep a search running. Data is fetched in chunks; memory is bounded.
/// </summary>
internal sealed class RemoteFileStream : Stream
{
    private const long KeptWhileSearchingBytes = 32L * 1024 * 1024;

    private readonly RemoteReading _reading;
    private readonly RemoteLink _link;
    private readonly string _path;
    private readonly RemoteCachedFile? _cached;
    private readonly int _chunkBytes;
    private readonly ContentCheck _check = new();
    private readonly LinkedList<(long Index, byte[] Bytes)> _chunks = new();
    private IRemoteFile? _file;
    private long _position;
    private bool _disposed;

    private RemoteFileStream(RemoteReading reading, RemoteLink link, string path, IRemoteFile? file, long length, RemoteCachedFile? cached)
    {
        (_reading, _link, _path, _file, Length, _cached) = (reading, link, path, file, length, cached);
        _chunkBytes = cached is null ? reading.Options.ChunkBytes : RemoteBlockCache.BlockBytes;
    }

    public static async Task<RemoteFileStream> OpenAsync(RemoteReading reading, RemoteEntry entry, CancellationToken cancellationToken)
    {
        var link = new RemoteLink(reading);
        IRemoteFile? file = null;
        try
        {
            while (true)
            {
                try
                {
                    file = await link.RunAsync(f => f.OpenAsync(entry.Path, cancellationToken), cancellationToken);
                    var length = await link.RunAsync(_ => file.GetLengthAsync(cancellationToken), cancellationToken);
                    var cached = reading.Cache is null || length == 0 ? null
                        : await reading.Cache.OpenAsync(reading.ProfileId, entry.Path, length, entry.ModifiedAt, file, cancellationToken);
                    reading.Activity.FileOpened(entry.Path);
                    return new RemoteFileStream(reading, link, entry.Path, file, length, cached);
                }
                catch (RemoteException ex) when (ex.IsTemporary)
                {
                    await (file?.DisposeAsync() ?? ValueTask.CompletedTask);
                    file = null;
                    await link.ReconnectAsync(ex, cancellationToken);
                    reading.Activity.SetState(RemoteState.Reading, entry.Path);
                }
            }
        }
        catch
        {
            await (file?.DisposeAsync() ?? ValueTask.CompletedTask);
            await link.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// While true, chunks that were read stay in memory up to a limit. Used for searching backwards for the last lines, so
    /// that reading them forwards afterwards does not transfer them a second time.
    /// </summary>
    public bool KeepChunks { get; set; }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length { get; }

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_position >= Length || buffer.Length == 0)
        {
            return 0;
        }

        var chunk = await GetChunkAsync(_position / _chunkBytes, cancellationToken);
        var start = (int)(_position % _chunkBytes);
        var count = Math.Min(buffer.Length, chunk.Length - start);
        if (count <= 0)
        {
            return 0;
        }

        chunk.AsMemory(start, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <summary>Only the zip reader calls this, for the directory of an archive, and never on the thread of the user interface.</summary>
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _position + offset, _ => Length + offset };
        return _position = target >= 0 ? target : throw new IOException("A position before the beginning of the file was requested.");
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _reading.Activity.FileClosed();
        await CloseFileAsync();
        await _link.DisposeAsync();
        await base.DisposeAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        base.Dispose(disposing);
    }

    private async ValueTask<byte[]> GetChunkAsync(long index, CancellationToken cancellationToken)
    {
        for (var node = _chunks.First; node is not null;)
        {
            var (current, next) = (node, node.Next);
            if (current.Value.Index == index)
            {
                return current.Value.Bytes;
            }

            if (!KeepChunks && current.Value.Index < index)
            {
                // Going forwards, what lies behind the position will not be needed again.
                _chunks.Remove(current);
            }

            node = next;
        }

        var offset = index * _chunkBytes;
        var expected = (int)Math.Min(_chunkBytes, Length - offset);
        var bytes = _cached?.TryRead(index, expected);
        if (bytes is null)
        {
            bytes = await FetchAsync(offset, expected, cancellationToken);
            _cached?.Write(index, bytes);
        }

        _chunks.AddLast((index, bytes));
        while (_chunks.Count > Math.Max(2, KeptWhileSearchingBytes / _chunkBytes))
        {
            _chunks.RemoveFirst();
        }

        return bytes;
    }

    private async Task<byte[]> FetchAsync(long offset, int count, CancellationToken cancellationToken)
    {
        var bytes = new byte[count];
        var done = 0;
        while (done < count)
        {
            try
            {
                var file = _file ??= await ReopenAsync(cancellationToken);
                var read = await _link.RunAsync(_ => file.ReadAsync(offset + done, bytes.AsMemory(done), cancellationToken), cancellationToken);
                if (read == 0)
                {
                    _reading.Activity.Warn($"{_path} became shorter while it was being read.");
                    return bytes[..done];
                }

                _check.Remember(bytes.AsSpan(done, read), offset + done + read);
                done += read;
                _link.Progress();
                _reading.Activity.Received(read);
                await _reading.Limiter.ThrottleAsync(read, cancellationToken);
            }
            catch (RemoteException ex) when (ex.IsTemporary)
            {
                await CloseFileAsync();
                await _link.ReconnectAsync(ex, cancellationToken);
                _reading.Activity.SetState(RemoteState.Reading, _path);
            }
        }

        return bytes;
    }

    private async Task<IRemoteFile> ReopenAsync(CancellationToken cancellationToken)
    {
        var file = await _link.RunAsync(f => f.OpenAsync(_path, cancellationToken), cancellationToken);
        if (_check.IsEmpty || await _link.RunAsync(_ => _check.MatchesAsync(file, cancellationToken), cancellationToken))
        {
            return file;
        }

        await file.DisposeAsync();
        throw new RemoteException(RemoteErrorKind.FileChanged,
            $"{_path} was replaced while the connection was interrupted, so reading cannot continue where it stopped. Read it again.");
    }

    private async Task CloseFileAsync()
    {
        if (Interlocked.Exchange(ref _file, null) is { } file)
        {
            await file.DisposeAsync();
        }
    }
}
