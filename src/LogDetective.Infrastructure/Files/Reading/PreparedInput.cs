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
    bool IsJsonArray)
{
    private const int SampleBytes = 64 * 1024;

    /// <summary>Reads a bounded sample of the input once and decides its encoding and parser.</summary>
    public static async Task<PreparedInput> PrepareAsync(
        LogInput input, LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var buffer = new byte[SampleBytes];
        int read;
        await using (var stream = input.Open())
        {
            read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        }

        var sample = buffer.AsSpan(0, read);
        var detected = EncodingDetector.Detect(sample);
        var encodingSetting = configuration.Get(FileSourceSettings.Encoding);
        if (encodingSetting is not null && !encodingSetting.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            detected = new DetectedEncoding(EncodingDetector.Resolve(encodingSetting), detected.PreambleLength,
                DetectionConfidence.High, "Configured by the user");
        }

        var text = detected.Encoding.GetString(sample[detected.PreambleLength..]);
        var lines = SplitSampleLines(text, complete: read < SampleBytes);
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

        return new PreparedInput(input, detected, detection, isJsonArray);
    }

    public StreamReader OpenReader()
    {
        // BOM detection stays on so a BOM is consumed; otherwise the decided encoding is used.
        return new StreamReader(Input.Open(), Encoding.Encoding, detectEncodingFromByteOrderMarks: true, bufferSize: 64 * 1024);
    }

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
