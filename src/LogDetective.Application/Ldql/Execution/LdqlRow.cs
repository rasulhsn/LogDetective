using LogDetective.Application.Fields;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Ldql.Execution;

public sealed record LdqlColumn(string Name, FieldType Type);

/// <summary>
/// One row of the pipeline. A record row has an entry and the values of EXTRACT and LET; a table row (after GROUP BY,
/// CORRELATE BY, SEQUENCE BY or SELECT) has one value per column.
/// </summary>
public sealed class LdqlRow(object?[] values, LogEntry? entry = null, object? detail = null)
{
    public object?[] Values { get; } = values;

    /// <summary>The record the row was made from, when there is exactly one.</summary>
    public LogEntry? Entry { get; } = entry;

    /// <summary>Structured details, such as a <see cref="Sequences.SequenceMatch"/>.</summary>
    public object? Detail { get; } = detail;
}
