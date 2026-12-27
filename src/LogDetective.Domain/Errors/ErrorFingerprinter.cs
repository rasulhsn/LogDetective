using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LogDetective.Domain.Logs;

namespace LogDetective.Domain.Errors;

/// <summary>
/// Deterministic fingerprinting of errors (FR-074, section 17). The same input and options always
/// produce the same fingerprint; nothing here is probabilistic or AI-driven.
/// </summary>
public sealed partial class ErrorFingerprinter(FingerprintOptions options)
{
    public ErrorFingerprinter() : this(FingerprintOptions.Default)
    {
    }

    public FingerprintOptions Options { get; } = options;

    /// <summary>True when the entry should take part in error analysis.</summary>
    public static bool IsErrorCandidate(LogEntry entry) =>
        entry.Severity is LogSeverity.Error or LogSeverity.Critical || entry.HasException;

    public ErrorSignature Compute(LogEntry entry)
    {
        var type = entry.ExceptionType?.Trim();
        var rawMessage = entry.ExceptionMessage ?? FirstLine(entry.Body);
        var message = NormalizeText(rawMessage);
        var frames = NormalizeStack(entry.StackTrace);

        var builder = new StringBuilder();
        builder.Append("type:").Append(type ?? "-").Append('\n');
        builder.Append("msg:").Append(message).Append('\n');
        foreach (var frame in frames)
        {
            builder.Append("at:").Append(frame).Append('\n');
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        var fingerprint = Convert.ToHexStringLower(hash.AsSpan(0, 10));

        var displayName = type is null ? Truncate(message, 160) : $"{type}: {Truncate(message, 140)}";
        return new ErrorSignature(fingerprint, displayName, type, message);
    }

    public string NormalizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var result = text.Trim();
        if (Options.NormalizeTimestamps)
        {
            result = TimestampRegex().Replace(result, "<ts>");
        }

        if (Options.NormalizeGuids)
        {
            result = GuidRegex().Replace(result, "<guid>");
        }

        if (Options.NormalizeHexAddresses)
        {
            result = HexAddressRegex().Replace(result, "<addr>");
            result = LongHexRegex().Replace(result, "<hex>");
        }

        if (Options.NormalizeQuotedValues)
        {
            result = QuotedRegex().Replace(result, m => $"{m.Value[0]}<val>{m.Value[0]}");
        }

        if (Options.NormalizeNumbers)
        {
            result = NumberRegex().Replace(result, "<n>");
        }

        return WhitespaceRegex().Replace(result, " ");
    }

    private IReadOnlyList<string> NormalizeStack(string? stackTrace)
    {
        if (string.IsNullOrWhiteSpace(stackTrace) || Options.MaxStackFrames <= 0)
        {
            return [];
        }

        var frames = new List<string>(Options.MaxStackFrames);
        foreach (var rawLine in stackTrace.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("at ", StringComparison.Ordinal) && !line.StartsWith("File \"", StringComparison.Ordinal))
            {
                continue;
            }

            if (Options.IgnoreLineNumbers)
            {
                line = LineNumberRegex().Replace(line, string.Empty);
            }

            line = FrameLocationRegex().Replace(line, string.Empty);
            frames.Add(line);
            if (frames.Count >= Options.MaxStackFrames)
            {
                break;
            }
        }

        return frames;
    }

    private static string FirstLine(string text)
    {
        var index = text.IndexOfAny(['\r', '\n']);
        return index < 0 ? text : text[..index];
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:[.,]\d+)?(?:Z|[+-]\d{2}:?\d{2})?")]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}\b")]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"\b0x[0-9a-fA-F]+\b")]
    private static partial Regex HexAddressRegex();

    [GeneratedRegex(@"\b(?=[0-9a-fA-F]*\d)(?=[0-9a-fA-F]*[a-fA-F])[0-9a-fA-F]{16,}\b")]
    private static partial Regex LongHexRegex();

    [GeneratedRegex(@"'[^'\r\n]{1,200}'|""[^""\r\n]{1,200}""")]
    private static partial Regex QuotedRegex();

    [GeneratedRegex(@"(?<![A-Za-z_])\d+(?:\.\d+)?")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@":line \d+|:\d+\)?$|, line \d+")]
    private static partial Regex LineNumberRegex();

    [GeneratedRegex(@" in [A-Za-z]:\\[^\s]*| in /[^\s]*")]
    private static partial Regex FrameLocationRegex();
}

/// <summary>Result of fingerprinting a single record.</summary>
public sealed record ErrorSignature(string Fingerprint, string DisplayName, string? ExceptionType, string NormalizedMessage);
