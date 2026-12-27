using System.Text.RegularExpressions;

namespace LogDetective.Infrastructure.Files.Parsing;

public sealed record ExtractedException(string? Type, string? Message, string? StackTrace);

/// <summary>
/// Recognises .NET, Java and Python exceptions inside free text (FR-012): exception type and message
/// lines, "at ..." frames, "Caused by:", inner exception markers and Python tracebacks.
/// </summary>
public static partial class ExceptionExtractor
{
    public static ExtractedException? Extract(IReadOnlyList<string> lines, int startIndex = 0)
    {
        string? type = null;
        string? message = null;
        var stackStart = -1;

        for (var i = startIndex; i < lines.Count; i++)
        {
            var line = lines[i];
            if (stackStart < 0 && IsStackLine(line))
            {
                stackStart = i;
            }

            if (type is null && ExceptionHeaderRegex().Match(line) is { Success: true } match)
            {
                type = match.Groups["type"].Value;
                message = match.Groups["msg"].Success ? match.Groups["msg"].Value.Trim() : null;
            }
        }

        // Python prints the exception after the traceback: the last "Type: message" line wins.
        if (lines.Skip(startIndex).Any(l => l.StartsWith("Traceback (most recent call last)", StringComparison.Ordinal)))
        {
            for (var i = lines.Count - 1; i >= startIndex; i--)
            {
                if (PythonExceptionRegex().Match(lines[i]) is { Success: true } py)
                {
                    type = py.Groups["type"].Value;
                    message = py.Groups["msg"].Value.Trim();
                    break;
                }
            }
        }

        if (type is null && stackStart < 0)
        {
            return null;
        }

        var stackTrace = stackStart >= 0 ? string.Join('\n', lines.Skip(stackStart)) : null;
        return new ExtractedException(type, string.IsNullOrEmpty(message) ? null : message, stackTrace);
    }

    public static ExtractedException? Extract(string text) =>
        string.IsNullOrWhiteSpace(text) ? null : Extract(text.Replace("\r\n", "\n").Split('\n'));

    /// <summary>True for lines that continue a record: stack frames, causes, tracebacks, indented text.</summary>
    public static bool IsContinuationLine(string line)
    {
        if (line.Length == 0)
        {
            return false;
        }

        if (char.IsWhiteSpace(line[0]))
        {
            return true;
        }

        return line.StartsWith("at ", StringComparison.Ordinal) ||
               line.StartsWith("Caused by:", StringComparison.Ordinal) ||
               line.StartsWith("--- End of", StringComparison.Ordinal) ||
               line.StartsWith("---> ", StringComparison.Ordinal) ||
               line.StartsWith("Traceback (most recent call last)", StringComparison.Ordinal) ||
               line.StartsWith("...", StringComparison.Ordinal) ||
               PythonExceptionRegex().IsMatch(line) ||
               JavaExceptionStartRegex().IsMatch(line);
    }

    private static bool IsStackLine(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith("at ", StringComparison.Ordinal) ||
               trimmed.StartsWith("File \"", StringComparison.Ordinal) ||
               trimmed.StartsWith("Traceback (most recent call last)", StringComparison.Ordinal) ||
               trimmed.StartsWith("--- End of", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"(?:^|\s|---> |Caused by: |Exception in thread ""[^""]*"" )(?<type>(?:[A-Za-z_][\w`]*\.)+(?=[A-Za-z_])[\w`]*?(?:Exception|Error|Fault|Failure)(?:`\d+)?)(?::\s?(?<msg>.*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex ExceptionHeaderRegex();

    [GeneratedRegex(@"^(?<type>(?:[A-Za-z_][A-Za-z0-9_]*\.)*(?=[A-Z])(?:[A-Za-z0-9_]+?(?:Error|Exception|Interrupt|Exit)|Exception)):\s?(?<msg>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex PythonExceptionRegex();

    [GeneratedRegex(@"^(?:[a-z][\w]*\.)+(?=[A-Z])\w*?(?:Exception|Error)(?::|$)", RegexOptions.CultureInvariant)]
    private static partial Regex JavaExceptionStartRegex();
}
