using System.Globalization;
using LogDetective.Application.Common;
using LogDetective.Application.Definitions;
using LogDetective.Application.Fields;
using LogDetective.Application.Parsing;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Parsing;

namespace LogDetective.Infrastructure.Files.Parsing.Profiles;

/// <summary>Offers the workspace's parser profiles next to the built-in parsers.</summary>
public sealed class ProfileParserProvider(IWorkspaceDefinitions definitions) : IRecordParserProvider
{
    public IReadOnlyList<ParserDescriptor> Available =>
        definitions.ParserProfiles.Select(p => new ParserDescriptor(p.SettingValue, p.Name)).ToList();

    public IRecordParser? TryCreate(ParserRequest request) =>
        definitions.ParserProfiles.FirstOrDefault(p => p.SettingValue == request.Format.ParserId) is { } profile ? Create(profile) : null;

    internal static IRecordParser Create(ParserProfile profile) => profile.Kind switch
    {
        ParserProfileKind.Json => new JsonProfileParser(profile),
        ParserProfileKind.Xml => new XmlProfileParser(profile),
        _ => new RegexProfileParser(profile),
    };
}

public sealed class ParserProfileService(FileConnectorOptions options, TimeProvider time) : IParserProfileService
{
    public IReadOnlyList<string> Validate(ParserProfile profile)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            errors.Add("Enter a name.");
        }

        switch (profile.Kind)
        {
            case ParserProfileKind.Regex:
                if (SafeRegex.Validate(profile.Pattern) is { } patternError)
                {
                    errors.Add($"Pattern: {patternError}");
                }
                else if (SafeRegex.Create(profile.Pattern!).GroupNames is { Count: 0 })
                {
                    errors.Add("Pattern: add named groups such as (?<timestamp>…) and (?<message>…).");
                }
                else
                {
                    var groups = GetSourceNames(profile);
                    errors.AddRange(profile.Fields.Where(f => !groups.Contains(f.Source)).Select(f => $"The pattern has no group named '{f.Source}'."));
                }

                if (!string.IsNullOrWhiteSpace(profile.RecordStartPattern) && SafeRegex.Validate(profile.RecordStartPattern) is { } startError)
                {
                    errors.Add($"Record start: {startError}");
                }

                break;
            case ParserProfileKind.Json:
                errors.AddRange(profile.Fields.Select(f => (f.Source, Error: FieldPath.Validate(f.Source))).Where(f => f.Error is not null).Select(f => $"'{f.Source}': {f.Error}"));
                break;
            case ParserProfileKind.Xml when string.IsNullOrWhiteSpace(profile.RecordElement):
                errors.Add("Enter the name of the XML element that holds one record.");
                break;
        }

        if (profile.Fields.Any(f => string.IsNullOrWhiteSpace(f.Source) || string.IsNullOrWhiteSpace(f.Target)))
        {
            errors.Add("Every field mapping needs a source and a target.");
        }

        errors.AddRange(profile.TimestampFormats.Where(f => !IsValidFormat(f)).Select(f => $"'{f}' is not a valid date format."));
        errors.AddRange(profile.LevelMap.Where(p => SeverityMapper.FromText(p.Value) == LogSeverity.Unknown).Select(p => $"'{p.Value}' is not a known level."));
        return errors;
    }

    public IReadOnlyList<string> GetSourceNames(ParserProfile profile) =>
        profile.Kind == ParserProfileKind.Regex && SafeRegex.Validate(profile.Pattern) is null ? SafeRegex.Create(profile.Pattern!).GroupNames : [];

    public ParserPreview Preview(ParserProfile profile, string sample, int maxRecords = 200)
    {
        var errors = Validate(profile);
        if (errors.Count > 0)
        {
            return new ParserPreview([], 0, 0, errors);
        }

        var parser = ProfileParserProvider.Create(profile);
        var aggregator = new MultilineAggregator(parser, options.MaxRecordLines, options.MaxRecordChars);
        var context = new ParseContext
        {
            SourceId = "preview", InputIndex = 0, InputName = "sample", Resource = LogEntry.EmptyFields,
            AssumeUtcForUnzoned = options.AssumeUtcForUnzoned, ObservedAt = time.GetUtcNow(),
        };
        var records = new List<LogEntry>();
        long number = 0;
        using var reader = new StringReader(sample);
        while (records.Count < maxRecords && reader.ReadLine() is { } line)
        {
            if (aggregator.Push(line, ++number) is { } raw && parser.Parse(raw, context) is { } entry)
            {
                records.Add(entry);
            }
        }

        if (records.Count < maxRecords && aggregator.Flush() is { } last && parser.Parse(last, context) is { } lastEntry)
        {
            records.Add(lastEntry);
        }

        return new ParserPreview(records, records.Count(r => r.IsMalformed), records.Count(r => r.Timestamp is null), []);
    }

    private static bool IsValidFormat(string format)
    {
        try
        {
            _ = DateTimeOffset.UnixEpoch.ToString(format, CultureInfo.InvariantCulture);
            return !string.IsNullOrWhiteSpace(format);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
