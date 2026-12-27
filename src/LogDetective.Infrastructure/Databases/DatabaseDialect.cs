using System.Data.Common;
using LogDetective.Domain.Sources;

namespace LogDetective.Infrastructure.Databases;

/// <summary>How the mapped timestamp column stores time. Decides how time-range parameters are passed.</summary>
public enum TimestampStorage
{
    /// <summary>Stores an offset (SQL Server datetimeoffset).</summary>
    Offset = 0,

    /// <summary>Stores an absolute instant returned as UTC (PostgreSQL timestamptz).</summary>
    Utc = 1,

    /// <summary>Stores a wall-clock time without zone (datetime, datetime2, timestamp).</summary>
    Unzoned = 2,

    /// <summary>Stores text. Time ranges are applied on this machine.</summary>
    Text = 3,
}

/// <summary>The SQL differences between SQL Server and PostgreSQL that matter for log queries.</summary>
public abstract class DatabaseDialect
{
    public abstract string Name { get; }

    public abstract string DefaultSchema { get; }

    public abstract string Quote(string identifier);

    /// <summary>A column as text, for LIKE and IN comparisons on columns of any type.</summary>
    public abstract string AsText(string expression);

    public abstract string LikeIgnoreCase(string textExpression, string parameter);

    public abstract string LikeMatchCase(string textExpression, string parameter);

    /// <summary>Wraps a SELECT with ordering and paging.</summary>
    public abstract string Page(string select, string orderBy, string takeParameter, string? skipParameter);

    public abstract DbConnection CreateConnection(LogSourceConfiguration configuration, string? password);

    /// <summary>Starts a transaction that cannot persist changes (read-only, or always rolled back).</summary>
    public abstract Task<DbTransaction> BeginReadOnlyAsync(DbConnection connection, CancellationToken cancellationToken);

    public abstract string VersionSql { get; }

    public abstract string SchemasSql { get; }

    /// <summary>Lists tables and views of schema <c>@schema</c>: columns name, type.</summary>
    public abstract string TablesSql { get; }

    /// <summary>Lists columns of <c>@schema</c>.<c>@table</c>: columns name, type.</summary>
    public abstract string ColumnsSql { get; }

    /// <summary>Returns 1 when the account may insert into <c>@object</c> (qualified name).</summary>
    public abstract string CanWriteSql { get; }

    public abstract TimestampStorage ClassifyTimestamp(DbDataReader reader, int ordinal);

    public virtual void SetParameter(DbParameter parameter, object value) => parameter.Value = value;

    public string QualifiedName(string? schema, string table) =>
        string.IsNullOrWhiteSpace(schema) ? Quote(table) : $"{Quote(schema)}.{Quote(table)}";

    /// <summary>Escapes LIKE wildcards; patterns use ESCAPE '\'.</summary>
    public virtual string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
}
