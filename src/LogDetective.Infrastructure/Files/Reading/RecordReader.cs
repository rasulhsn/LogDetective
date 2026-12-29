using System.Runtime.CompilerServices;
using System.Text.Json;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Files.Parsing;

namespace LogDetective.Infrastructure.Files.Reading;

/// <summary>Reads the records of one prepared input from beginning to end. Used for every file that is not indexed, wherever it is.</summary>
internal sealed class RecordReader(ParserFactory parsers, FileConnectorOptions options)
{
    public async IAsyncEnumerable<LogEntry> ReadAsync(
        PreparedInput prepared, ParseContext context, LogSourceConfiguration configuration, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (prepared.IsJsonArray)
        {
            await foreach (var entry in ReadJsonArrayAsync(prepared, context, cancellationToken))
            {
                yield return entry;
            }

            yield break;
        }

        var parser = parsers.Create(prepared.Format, configuration.Get(FileSourceSettings.RecordStartPattern));
        using var reader = await prepared.OpenReaderAsync(options.MaxRecordChars + 1, cancellationToken);
        long lineNumber = 0;
        await foreach (var entry in ReadLinesAsync(reader, parser, context, _ => ++lineNumber, cancellationToken))
        {
            yield return entry;
        }
    }

    /// <param name="numberOf">Identifies the line that was read last, for the ids of the records.</param>
    public async IAsyncEnumerable<LogEntry> ReadLinesAsync(
        LineReader reader, IRecordParser parser, ParseContext context, Func<LineReader, long> numberOf, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var aggregator = new MultilineAggregator(parser, options.MaxRecordLines, options.MaxRecordChars);
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (aggregator.Push(line, numberOf(reader)) is { } record && parser.Parse(record, context) is { } entry)
            {
                yield return entry;
            }
        }

        if (aggregator.Flush() is { } last && parser.Parse(last, context) is { } lastEntry)
        {
            yield return lastEntry;
        }
    }

    private static async IAsyncEnumerable<LogEntry> ReadJsonArrayAsync(
        PreparedInput prepared,
        ParseContext context,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var stream = await prepared.Input.OpenAsync(cancellationToken);
        long index = 0;
        var elements = JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(stream, cancellationToken: cancellationToken);
        await using var enumerator = elements.GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            JsonElement element = default;
            JsonException? failure = null;
            var hasNext = false;
            try
            {
                hasNext = await enumerator.MoveNextAsync();
                if (hasNext)
                {
                    element = enumerator.Current;
                }
            }
            catch (JsonException ex)
            {
                failure = ex;
            }

            if (failure is not null)
            {
                // The array is broken from here on; report it as a malformed record and stop this input.
                yield return new LogEntry
                {
                    RecordId = context.RecordId(index + 1),
                    SourceId = context.SourceId,
                    Body = $"JSON array could not be read beyond element {index}: {failure.Message}",
                    ObservedTimestamp = context.ObservedAt,
                    Resource = context.Resource,
                    ParseDiagnostic = failure.Message, ParseProblem = ParseProblem.InvalidContent,
                };
                yield break;
            }

            if (!hasNext)
            {
                yield break;
            }

            index++;
            yield return JsonRecordNormalizer.Normalize(
                element, element.GetRawText(), context.RecordId(index), $"{context.InputName}[{index - 1}]", context);
        }
    }
}
