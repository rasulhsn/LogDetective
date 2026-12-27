using LogDetective.Domain.Logs;
using LogDetective.Domain.Parsing;

namespace LogDetective.Application.Parsing;

/// <summary>Checks a parser profile and tries it on a sample before it is used on real files.</summary>
public interface IParserProfileService
{
    /// <summary>Problems that prevent the profile from working. Empty when it is usable.</summary>
    IReadOnlyList<string> Validate(ParserProfile profile);

    ParserPreview Preview(ParserProfile profile, string sample, int maxRecords = 200);

    /// <summary>Value names the profile extracts, offered as sources for field mappings.</summary>
    IReadOnlyList<string> GetSourceNames(ParserProfile profile);
}

public sealed record ParserPreview(IReadOnlyList<LogEntry> Records, int Malformed, int WithoutTimestamp, IReadOnlyList<string> Errors);
