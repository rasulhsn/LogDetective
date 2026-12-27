using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Export;

public enum ExportFormat
{
    Csv = 0,
    Json = 1,
    JsonLines = 2,
    Text = 3,
}

/// <summary>
/// Streams records to disk in the supported formats (FR-089..091). Records are written as they are enumerated;
/// the full export is never assembled in memory.
/// </summary>
public sealed class LogExportService
{
    private static readonly string[] CsvColumns =
    [
        "Timestamp", "Severity", "SeverityText", "Service", "Host", "Message", "CorrelationId", "TraceId",
        "SpanId", "ExceptionType", "ExceptionMessage", "Source", "RecordId",
    ];

    private static readonly JsonSerializerOptions AttributeJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static ExportFormat FormatFromPath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".csv" => ExportFormat.Csv,
            ".json" => ExportFormat.Json,
            ".jsonl" or ".ndjson" => ExportFormat.JsonLines,
            _ => ExportFormat.Text,
        };

    public Task<long> ExportAsync(
        IEnumerable<LogEntry> entries, Stream output, ExportFormat format, CancellationToken cancellationToken) =>
        ExportAsync(ToAsync(entries), output, format, cancellationToken);

    public async Task<long> ExportAsync(
        IAsyncEnumerable<LogEntry> entries, Stream output, ExportFormat format, CancellationToken cancellationToken)
    {
        return format switch
        {
            ExportFormat.Csv => await WriteCsvAsync(entries, output, cancellationToken),
            ExportFormat.Json => await WriteJsonAsync(entries, output, cancellationToken),
            ExportFormat.JsonLines => await WriteJsonLinesAsync(entries, output, cancellationToken),
            _ => await WriteTextAsync(entries, output, cancellationToken),
        };
    }

    private static async Task<long> WriteCsvAsync(IAsyncEnumerable<LogEntry> entries, Stream output, CancellationToken ct)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(true), 64 * 1024, leaveOpen: true);
        await writer.WriteLineAsync(string.Join(",", CsvColumns));
        long count = 0;
        var fields = new string?[CsvColumns.Length];
        await foreach (var e in entries.WithCancellation(ct))
        {
            fields[0] = e.Timestamp?.ToString("O", CultureInfo.InvariantCulture);
            fields[1] = e.Severity.ToString();
            fields[2] = e.SeverityText;
            fields[3] = e.ServiceName;
            fields[4] = e.HostName;
            fields[5] = e.Body;
            fields[6] = e.CorrelationId;
            fields[7] = e.TraceId;
            fields[8] = e.SpanId;
            fields[9] = e.ExceptionType;
            fields[10] = e.ExceptionMessage;
            fields[11] = e.SourceId;
            fields[12] = e.RecordId;
            await writer.WriteLineAsync(string.Join(",", fields.Select(EscapeCsv)));
            count++;
        }

        return count;
    }

    private static async Task<long> WriteJsonAsync(IAsyncEnumerable<LogEntry> entries, Stream output, CancellationToken ct)
    {
        await using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        writer.WriteStartArray();
        long count = 0;
        await foreach (var e in entries.WithCancellation(ct))
        {
            WriteEntry(writer, e);
            if (++count % 1000 == 0)
            {
                await writer.FlushAsync(ct);
            }
        }

        writer.WriteEndArray();
        await writer.FlushAsync(ct);
        return count;
    }

    private static async Task<long> WriteJsonLinesAsync(IAsyncEnumerable<LogEntry> entries, Stream output, CancellationToken ct)
    {
        long count = 0;
        var newline = "\n"u8.ToArray();
        await using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        await foreach (var e in entries.WithCancellation(ct))
        {
            WriteEntry(writer, e);
            await writer.FlushAsync(ct);
            writer.Reset();
            await output.WriteAsync(newline, ct);
            count++;
        }

        return count;
    }

    private static async Task<long> WriteTextAsync(IAsyncEnumerable<LogEntry> entries, Stream output, CancellationToken ct)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), 64 * 1024, leaveOpen: true);
        long count = 0;
        await foreach (var e in entries.WithCancellation(ct))
        {
            // The original record is the most faithful text form; fall back to a rendered line.
            if (e.RawRecord is not null)
            {
                await writer.WriteLineAsync(e.RawRecord);
            }
            else
            {
                await writer.WriteLineAsync(
                    $"{e.Timestamp?.ToString("O", CultureInfo.InvariantCulture) ?? "-"} [{e.SeverityText ?? e.Severity.ToString()}] {e.Body}");
                if (e.StackTrace is not null)
                {
                    await writer.WriteLineAsync(e.StackTrace);
                }
            }

            count++;
        }

        return count;
    }

    private static void WriteEntry(Utf8JsonWriter writer, LogEntry e)
    {
        writer.WriteStartObject();
        WriteString(writer, "recordId", e.RecordId);
        WriteString(writer, "timestamp", e.Timestamp?.ToString("O", CultureInfo.InvariantCulture));
        WriteString(writer, "observedTimestamp", e.ObservedTimestamp?.ToString("O", CultureInfo.InvariantCulture));
        if (e.SeverityNumber is { } number)
        {
            writer.WriteNumber("severityNumber", number);
        }

        WriteString(writer, "severityText", e.SeverityText);
        writer.WriteString("severity", e.Severity.ToString());
        writer.WriteString("body", e.Body);
        WriteString(writer, "traceId", e.TraceId);
        WriteString(writer, "spanId", e.SpanId);
        WriteString(writer, "correlationId", e.CorrelationId);
        WriteString(writer, "exceptionType", e.ExceptionType);
        WriteString(writer, "exceptionMessage", e.ExceptionMessage);
        WriteString(writer, "stackTrace", e.StackTrace);
        WriteString(writer, "serviceName", e.ServiceName);
        WriteString(writer, "environment", e.Environment);
        WriteString(writer, "hostName", e.HostName);
        writer.WriteString("sourceId", e.SourceId);
        WriteString(writer, "originalRecordId", e.OriginalRecordId);
        WriteDictionary(writer, "resource", e.Resource);
        WriteDictionary(writer, "attributes", e.Attributes);
        WriteString(writer, "parseDiagnostic", e.ParseDiagnostic);
        writer.WriteEndObject();
    }

    private static void WriteString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteDictionary(Utf8JsonWriter writer, string name, IReadOnlyDictionary<string, object?> values)
    {
        if (values.Count == 0)
        {
            return;
        }

        writer.WritePropertyName(name);
        writer.WriteStartObject();
        foreach (var (key, value) in values)
        {
            writer.WritePropertyName(key);
            JsonSerializer.Serialize(writer, value, AttributeJsonOptions);
        }

        writer.WriteEndObject();
    }

    /// <summary>Quotes CSV fields and neutralises spreadsheet formula injection.</summary>
    internal static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        var needsQuotes = value.AsSpan().IndexOfAny(",\"\r\n") >= 0 || value[0] == '\'';
        return needsQuotes ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    private static async IAsyncEnumerable<LogEntry> ToAsync(IEnumerable<LogEntry> entries)
    {
        foreach (var entry in entries)
        {
            yield return entry;
        }

        await Task.CompletedTask;
    }
}
