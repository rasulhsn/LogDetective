using LogDetective.Application.Common;

namespace LogDetective.Infrastructure.Files.Parsing;

/// <summary>Creates a fresh parser instance per input from the registered providers.</summary>
public sealed class ParserFactory(IEnumerable<IRecordParserProvider> providers)
{
    public const string Automatic = "auto";

    private readonly IReadOnlyList<IRecordParserProvider> _providers = providers.ToList();

    public IReadOnlyList<ParserDescriptor> Available =>
        [new(Automatic, "Automatic detection"), .. _providers.SelectMany(p => p.Available)];

    public bool IsKnown(string parserId) => Available.Any(p => p.Id == parserId);

    public IRecordParser Create(FormatDetection format, string? recordStartPattern)
    {
        var request = new ParserRequest(format, recordStartPattern);
        foreach (var provider in _providers)
        {
            if (provider.TryCreate(request) is { } parser)
            {
                return parser;
            }
        }

        throw new LogSourceException(SourceErrorCategory.Configuration, $"The parser '{format.ParserId}' is not available.");
    }
}

/// <summary>The parsers that ship with the application.</summary>
public sealed class BuiltInParserProvider : IRecordParserProvider
{
    public IReadOnlyList<ParserDescriptor> Available { get; } =
    [
        new(PlainTextParser.ParserId, "Plain text (timestamp / level)"),
        new(JsonLinesParser.ParserId, "JSON Lines / NDJSON"),
        new(CsvParser.ParserId, "CSV"),
        new(W3cParser.ParserId, "W3C extended (IIS)"),
    ];

    public IRecordParser? TryCreate(ParserRequest request) => request.Format.ParserId switch
    {
        // "json" is a JSON array; when the file turns out not to be one it is read line by line.
        JsonLinesParser.ParserId or "json" => new JsonLinesParser(),
        CsvParser.ParserId => new CsvParser(),
        W3cParser.ParserId => new W3cParser(),
        PlainTextParser.ParserId => new PlainTextParser(
            request.Format.HeaderMode,
            string.IsNullOrWhiteSpace(request.RecordStartPattern) ? null : SafeRegex.Create(request.RecordStartPattern)),
        _ => null,
    };
}
