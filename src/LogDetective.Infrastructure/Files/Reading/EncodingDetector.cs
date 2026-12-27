using System.Text;

namespace LogDetective.Infrastructure.Files.Reading;

public enum DetectionConfidence
{
    Low = 0,
    Medium = 1,
    High = 2,
}

public sealed record DetectedEncoding(Encoding Encoding, int PreambleLength, DetectionConfidence Confidence, string Reason)
{
    public string Name => Encoding.WebName;
}

/// <summary>
/// Detects UTF-8 (with/without BOM), UTF-16 LE/BE and UTF-32 from BOMs and content, falling back to
/// Windows-1252 for non-UTF-8 single-byte text (FR-013). The user can always override the result.
/// </summary>
public static class EncodingDetector
{
    private const int SampleSize = 64 * 1024;

    static EncodingDetector()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static Encoding Windows1252 => Encoding.GetEncoding(1252);

    public static DetectedEncoding Detect(Stream stream)
    {
        var buffer = new byte[SampleSize];
        var read = ReadSample(stream, buffer);
        return Detect(buffer.AsSpan(0, read));
    }

    public static DetectedEncoding Detect(ReadOnlySpan<byte> sample)
    {
        if (sample.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return new(new UTF8Encoding(false), 3, DetectionConfidence.High, "UTF-8 byte order mark");
        }

        if (sample.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0x00, 0x00]))
        {
            return new(new UTF32Encoding(false, false), 4, DetectionConfidence.High, "UTF-32 LE byte order mark");
        }

        if (sample.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return new(new UnicodeEncoding(false, false), 2, DetectionConfidence.High, "UTF-16 LE byte order mark");
        }

        if (sample.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return new(new UnicodeEncoding(true, false), 2, DetectionConfidence.High, "UTF-16 BE byte order mark");
        }

        if (sample.IsEmpty)
        {
            return new(new UTF8Encoding(false), 0, DetectionConfidence.Low, "Empty file, assuming UTF-8");
        }

        // UTF-16 without BOM: ASCII-range text has a zero in every other byte.
        var evenZeros = 0;
        var oddZeros = 0;
        var pairs = Math.Min(sample.Length / 2, 4096);
        for (var i = 0; i < pairs; i++)
        {
            if (sample[2 * i] == 0)
            {
                evenZeros++;
            }

            if (sample[2 * i + 1] == 0)
            {
                oddZeros++;
            }
        }

        if (pairs > 8 && oddZeros > pairs * 0.4 && evenZeros < pairs * 0.05)
        {
            return new(new UnicodeEncoding(false, false), 0, DetectionConfidence.Medium, "UTF-16 LE pattern without byte order mark");
        }

        if (pairs > 8 && evenZeros > pairs * 0.4 && oddZeros < pairs * 0.05)
        {
            return new(new UnicodeEncoding(true, false), 0, DetectionConfidence.Medium, "UTF-16 BE pattern without byte order mark");
        }

        var (isValidUtf8, hasMultiByte) = ValidateUtf8(sample);
        if (isValidUtf8)
        {
            return hasMultiByte
                ? new(new UTF8Encoding(false), 0, DetectionConfidence.High, "Valid UTF-8 multi-byte sequences")
                : new(new UTF8Encoding(false), 0, DetectionConfidence.Medium, "ASCII content, read as UTF-8");
        }

        return new(Windows1252, 0, DetectionConfidence.Low, "Invalid UTF-8; assumed Windows-1252. Override the encoding if text looks wrong.");
    }

    public static Encoding Resolve(string name)
    {
        return name.ToLowerInvariant() switch
        {
            "utf-8" or "utf8" => new UTF8Encoding(false),
            "utf-16" or "utf-16le" or "unicode" => new UnicodeEncoding(false, true),
            "utf-16be" or "unicodefffe" => new UnicodeEncoding(true, true),
            "windows-1252" or "cp1252" => Windows1252,
            _ => Encoding.GetEncoding(name),
        };
    }

    private static int ReadSample(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static (bool Valid, bool HasMultiByte) ValidateUtf8(ReadOnlySpan<byte> data)
    {
        var hasMultiByte = false;
        var i = 0;
        while (i < data.Length)
        {
            var b = data[i];
            if (b < 0x80)
            {
                i++;
                continue;
            }

            int length;
            if ((b & 0xE0) == 0xC0 && b >= 0xC2)
            {
                length = 2;
            }
            else if ((b & 0xF0) == 0xE0)
            {
                length = 3;
            }
            else if ((b & 0xF8) == 0xF0 && b <= 0xF4)
            {
                length = 4;
            }
            else
            {
                return (false, hasMultiByte);
            }

            if (i + length > data.Length)
            {
                // Sequence cut by the sample boundary: not evidence of invalid UTF-8.
                break;
            }

            for (var j = 1; j < length; j++)
            {
                if ((data[i + j] & 0xC0) != 0x80)
                {
                    return (false, hasMultiByte);
                }
            }

            hasMultiByte = true;
            i += length;
        }

        return (true, hasMultiByte);
    }
}
