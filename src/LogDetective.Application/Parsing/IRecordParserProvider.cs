namespace LogDetective.Application.Parsing;

public sealed record ParserDescriptor(string Id, string DisplayName);

public sealed record FormatDetection(string ParserId, double Confidence, bool HeaderMode, string Explanation)
{
    /// <summary>Below this confidence the result is a fallback that the user should confirm (FR-015).</summary>
    public const double ConfidenceThreshold = 0.6;

    public bool IsConfident => Confidence >= ConfidenceThreshold;
}

public sealed record ParserRequest(FormatDetection Format, string? RecordStartPattern);

/// <summary>
/// Extension point for file formats. Register an implementation to add parsers; nothing else has to change.
/// </summary>
public interface IRecordParserProvider
{
    /// <summary>Parsers offered in the source editor. May change while the application runs.</summary>
    IReadOnlyList<ParserDescriptor> Available { get; }

    /// <summary>Creates a new parser instance for one input, or returns null when the id belongs to another provider.</summary>
    IRecordParser? TryCreate(ParserRequest request);
}
