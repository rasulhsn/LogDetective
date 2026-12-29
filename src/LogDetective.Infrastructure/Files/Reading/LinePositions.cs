using System.Text;

namespace LogDetective.Infrastructure.Files.Reading;

/// <summary>Finds places in a file at which reading can begin without cutting a line or a character.</summary>
internal static class LinePositions
{
    private const int BlockBytes = 64 * 1024;

    /// <summary>The offset where the last <paramref name="lines"/> lines start, found by reading backwards from <paramref name="length"/>.</summary>
    public static async Task<long> StartOfLastLinesAsync(Stream stream, long length, int lines, Encoding encoding, CancellationToken cancellationToken)
    {
        var newline = encoding.GetBytes("\n");
        var block = new byte[BlockBytes];
        var found = 0;
        // Blocks begin at multiples of the character size, so a line break is never split between two of them.
        var position = length / newline.Length * newline.Length;
        while (position > 0)
        {
            var size = (int)Math.Min(BlockBytes, position);
            position -= size;
            stream.Seek(position, SeekOrigin.Begin);
            await stream.ReadExactlyAsync(block.AsMemory(0, size), cancellationToken);
            for (var i = size - newline.Length; i >= 0; i -= newline.Length)
            {
                // The line break that ends the last line does not count.
                if (block.AsSpan(i, newline.Length).SequenceEqual(newline) && position + i + newline.Length < length && ++found >= lines)
                {
                    return position + i + newline.Length;
                }
            }
        }

        return 0;
    }

    /// <summary>The first beginning of a line at or after <paramref name="offset"/>; <paramref name="length"/> when there is none.</summary>
    public static async Task<long> NextLineStartAsync(Stream stream, long offset, long length, Encoding encoding, CancellationToken cancellationToken)
    {
        if (offset <= 0)
        {
            return 0;
        }

        var newline = encoding.GetBytes("\n");
        var block = new byte[BlockBytes];
        // Looking at the character before as well: when it is a line break, the offset is the beginning of a line itself.
        var position = Math.Max(0, (offset / newline.Length * newline.Length) - newline.Length);
        while (position < length)
        {
            stream.Seek(position, SeekOrigin.Begin);
            var size = (int)Math.Min(BlockBytes, length - position) / newline.Length * newline.Length;
            if (size == 0)
            {
                break;
            }

            await stream.ReadExactlyAsync(block.AsMemory(0, size), cancellationToken);
            for (var i = 0; i < size; i += newline.Length)
            {
                if (block.AsSpan(i, newline.Length).SequenceEqual(newline))
                {
                    return position + i + newline.Length;
                }
            }

            position += size;
        }

        return length;
    }
}
