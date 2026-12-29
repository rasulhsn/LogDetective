using System.IO.Compression;
using LogDetective.Application.Common;
using LogDetective.Application.Masking;
using LogDetective.Application.Remote;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Files;
using LogDetective.Infrastructure.Files.Reading;

namespace LogDetective.Infrastructure.Sftp;

/// <summary>
/// Shows the end of a file, because that is where the latest records are, or the beginning of a compressed one, which cannot
/// be entered in the middle. The user's masking applies as it does everywhere else.
/// </summary>
public sealed class RemotePreviewer(SensitiveDataMasker masker) : IRemotePreviewer
{
    private const int HeadBytes = 16 * 1024;
    private const int TailBytes = 16 * 1024;

    public async Task<RemotePreview> PreviewAsync(RemoteLease connection, RemoteEntry file, CancellationToken cancellationToken)
    {
        if (!file.IsFile)
        {
            return new RemotePreview(null, null, null, "Only files can be shown.");
        }

        if (file.Size == 0)
        {
            return new RemotePreview(null, null, null, "The file is empty.");
        }

        if (RemoteTransferEstimate.IsZip(file.Name))
        {
            return new RemotePreview(null, "Zip archive", null, $"The log files inside are read when the source is searched ({ByteText.Format(file.Size)}).");
        }

        return await connection.RunAsync(async files =>
        {
            await using var opened = await files.OpenAsync(file.Path, cancellationToken);
            var head = await ReadAsync(opened, 0, HeadBytes, cancellationToken);
            if (RemoteTransferEstimate.IsGzip(file.Name))
            {
                return Describe(file, Unpack(head), [], "Beginning of the compressed file");
            }

            var length = await opened.GetLengthAsync(cancellationToken);
            return length <= HeadBytes
                ? Describe(file, head, [], "Complete file")
                : Describe(file, head, await ReadAsync(opened, Math.Max(0, length - TailBytes), TailBytes, cancellationToken), $"Last {ByteText.Format(TailBytes)} of {ByteText.Format(length)}");
        }, cancellationToken);
    }

    private RemotePreview Describe(RemoteEntry file, byte[] head, byte[] tail, string note)
    {
        if (head.Length == 0)
        {
            return new RemotePreview(null, null, null, "The content could not be unpacked.");
        }

        var prepared = PreparedInput.Decide(new LogInput(file.Name, file.Path, null, false), head, new LogSourceConfiguration());
        var encoding = prepared.Encoding.Encoding;
        var text = tail.Length > 0 ? encoding.GetString(Align(tail, file, encoding.GetByteCount("\n"))) : encoding.GetString(head.AsSpan(prepared.Encoding.PreambleLength));
        if (text.Contains('\0'))
        {
            return new RemotePreview(null, "Not a text file", null, "The content is not text, so it is not shown.");
        }

        if (tail.Length > 0 && text.IndexOf('\n') is >= 0 and var firstBreak && firstBreak < text.Length - 1)
        {
            // The part begins somewhere inside a line.
            text = text[(firstBreak + 1)..];
        }

        return new RemotePreview(masker.Apply(text), prepared.IsJsonArray ? "json" : prepared.Format.ParserId, encoding.WebName, note) { IsEnd = tail.Length > 0 };
    }

    /// <summary>The part starts at an arbitrary byte; characters of UTF-16 and UTF-32 start only at multiples of their size.</summary>
    private static ReadOnlySpan<byte> Align(byte[] tail, RemoteEntry file, int unit) => tail.AsSpan((int)((unit - ((file.Size - tail.Length) % unit)) % unit));

    private static async Task<byte[]> ReadAsync(IRemoteFile file, long offset, int count, CancellationToken cancellationToken)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count && await file.ReadAsync(offset + read, buffer.AsMemory(read), cancellationToken) is > 0 and var part)
        {
            read += part;
        }

        return buffer[..read];
    }

    private static byte[] Unpack(byte[] compressed)
    {
        var result = new byte[HeadBytes];
        var read = 0;
        try
        {
            using var stream = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
            while (read < result.Length && stream.Read(result, read, result.Length - read) is > 0 and var part)
            {
                read += part;
            }
        }
        catch (InvalidDataException)
        {
            // The input ends in the middle of the archive, or it is none. What was unpacked until here is enough.
        }

        return result[..read];
    }
}
