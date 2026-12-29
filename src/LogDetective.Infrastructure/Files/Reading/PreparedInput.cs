using System.Text;
using LogDetective.Application.Sources;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Files.Parsing;

namespace LogDetective.Infrastructure.Files.Reading;

/// <summary>Encoding and format decided for one input before it is read.</summary>
public sealed record PreparedInput(
    LogInput Input,
    DetectedEncoding Encoding,
    FormatDetection Format,
    bool IsJsonArray,
    IReadOnlyList<string> FirstLines)
{
    /// <summary>How much of an input is looked at.</summary>
    public const int SampleBytes = 64 * 1024;

    /// <summary>Reads a bounded sample of the input once and decides its encoding and parser.</summary>
    public static async Task<PreparedInput> PrepareAsync(
        LogInput input, LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var buffer = new byte[SampleBytes];
        int read;
        await using (var stream = await input.OpenAsync(cancellationToken))
        {
            read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        }

        return Decide(input, buffer.AsSpan(0, read), configuration);
    }

    /// <summary>Decides encoding and parser from the first bytes of the input.</summary>
    public static PreparedInput Decide(LogInput input, ReadOnlySpan<byte> sample, LogSourceConfiguration configuration)
    {
        var detected = EncodingDetector.Detect(sample);
        var encodingSetting = configuration.Get(FileSourceSettings.Encoding);
        // A byte order mark states the encoding, so it counts more than the setting.
        if (detected.PreambleLength == 0 && encodingSetting is not null && !encodingSetting.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            detected = new DetectedEncoding(EncodingDetector.Resolve(encodingSetting), detected.PreambleLength,
                DetectionConfidence.High, "Configured by the user");
        }

        var text = detected.Encoding.GetString(sample[detected.PreambleLength..]);
        var lines = SplitSampleLines(text, complete: sample.Length < SampleBytes);
        var isJsonArray = text.TrimStart().StartsWith('[') && Path.GetExtension(input.LogicalName)
            .Equals(".json", StringComparison.OrdinalIgnoreCase);

        var detection = FormatDetector.Detect(lines, input.LogicalName);
        var parserSetting = configuration.Get(FileSourceSettings.Parser);
        if (parserSetting is not null && !parserSetting.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var headerMode = parserSetting == PlainTextParser.ParserId &&
                             lines.Count(PlainTextParser.HasHeader) * 2 >= Math.Max(1, lines.Count(l => !ExceptionExtractor.IsContinuationLine(l)));
            detection = new FormatDetection(parserSetting, 1.0, headerMode, "Configured by the user");
            isJsonArray &= parserSetting is "json" or JsonLinesParser.ParserId;
        }

        return new PreparedInput(input, detected, detection, isJsonArray, lines);
    }

    public async ValueTask<LineReader> OpenReaderAsync(int maxLineChars, CancellationToken cancellationToken) =>
        new(await Input.OpenAsync(cancellationToken), Encoding.Encoding, maxLineChars);

    private static List<string> SplitSampleLines(string text, bool complete)
    {
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (!complete && lines.Count > 1)
        {
            lines.RemoveAt(lines.Count - 1); // the last line may be cut by the sample boundary
        }

        return lines.Take(FormatDetector.SampleLines).ToList();
    }
}
