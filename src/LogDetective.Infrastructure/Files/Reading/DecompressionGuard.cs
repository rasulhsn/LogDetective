namespace LogDetective.Infrastructure.Files.Reading;

/// <summary>Limits for compressed inputs, so a hostile archive cannot run the machine out of time or disk.</summary>
public static class DecompressionLimits
{
    /// <summary>Largest decompressed size of one input.</summary>
    public const long MaxBytes = 20L * 1024 * 1024 * 1024;

    public const int MaxArchiveEntries = 10_000;
}

/// <summary>Stops reading once more than <paramref name="maxBytes"/> have been decompressed.</summary>
internal sealed class DecompressionGuard(Stream inner, long maxBytes, IDisposable? owner = null) : Stream
{
    private long _total;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Count(await inner.ReadAsync(buffer, cancellationToken));

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
            owner?.Dispose();
        }

        base.Dispose(disposing);
    }

    private int Count(int read)
    {
        _total += read;
        return _total <= maxBytes
            ? read
            : throw new InvalidDataException($"The compressed file expands to more than {maxBytes / (1024 * 1024)} MB. Reading was stopped.");
    }
}
