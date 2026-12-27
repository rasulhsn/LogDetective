using System.Text;
using System.Text.Json;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Semantics;

namespace LogDetective.Application.Export;

/// <summary>Writes the result of an LDQL query as CSV or as one JSON object per line.</summary>
public static class TableExport
{
    public static async Task WriteAsync(
        IReadOnlyList<LdqlColumn> columns, IEnumerable<LdqlRow> rows, Stream output, ExportFormat format, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(format == ExportFormat.Csv), 64 * 1024, leaveOpen: true);
        if (format == ExportFormat.Csv)
        {
            await writer.WriteLineAsync(string.Join(",", columns.Select(c => LogExportService.EscapeCsv(c.Name))));
        }

        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(format == ExportFormat.Csv
                ? string.Join(",", row.Values.Select(Csv))
                : JsonSerializer.Serialize(columns.Select((c, i) => (c.Name, Value: Json(row.Values[i]))).ToDictionary(p => p.Name, p => p.Value)));
        }
    }

    /// <summary>Numbers stay numbers; only text can start a spreadsheet formula and is escaped.</summary>
    private static string Csv(object? value) => value is long or double ? Values.ToText(value)! : LogExportService.EscapeCsv(Values.ToText(value));

    private static object? Json(object? value) => value is null or long or double or bool ? value : Values.ToText(value);
}
