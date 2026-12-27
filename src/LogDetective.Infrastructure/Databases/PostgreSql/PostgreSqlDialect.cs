using System.Data;
using System.Data.Common;
using LogDetective.Domain.Sources;
using Npgsql;

namespace LogDetective.Infrastructure.Databases.PostgreSql;

public sealed class PostgreSqlDialect : DatabaseDialect
{
    public static readonly PostgreSqlDialect Instance = new();

    public override string Name => "PostgreSQL";

    public override string DefaultSchema => "public";

    public override string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public override string AsText(string expression) => $"CAST({expression} AS text)";

    public override string LikeIgnoreCase(string textExpression, string parameter) => $"{textExpression} ILIKE {parameter} ESCAPE '\\'";

    public override string LikeMatchCase(string textExpression, string parameter) => $"{textExpression} LIKE {parameter} ESCAPE '\\'";

    public override string Page(string select, string orderBy, string takeParameter, string? skipParameter) =>
        $"{select} ORDER BY {orderBy} LIMIT {takeParameter}" + (skipParameter is null ? string.Empty : $" OFFSET {skipParameter}");

    public override DbConnection CreateConnection(LogSourceConfiguration configuration, string? password)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = configuration.Get(DatabaseSettings.Host) ?? "localhost",
            Port = configuration.GetInt(DatabaseSettings.Port, 5432),
            Database = configuration.Get(DatabaseSettings.Database),
            Username = configuration.Get(DatabaseSettings.Username),
            Password = password,
            ApplicationName = "Log Detective",
            Timeout = Math.Clamp(configuration.GetInt(DatabaseSettings.ConnectTimeoutSeconds, 15), 1, 300),
            MaxPoolSize = 10,
            SslMode = (configuration.Get(DatabaseSettings.Encryption) ?? "prefer") switch
            {
                "disable" => SslMode.Disable,
                "require" => SslMode.Require,
                "verify-ca" => SslMode.VerifyCA,
                "verify-full" => SslMode.VerifyFull,
                _ => SslMode.Prefer,
            },
        };

        return new NpgsqlConnection(builder.ConnectionString);
    }

    public override async Task<DbTransaction> BeginReadOnlyAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SET TRANSACTION READ ONLY";
        await command.ExecuteNonQueryAsync(cancellationToken);
        return transaction;
    }

    public override string VersionSql => "SELECT version()";

    public override string SchemasSql =>
        "SELECT schema_name FROM information_schema.schemata WHERE schema_name NOT IN ('pg_catalog','information_schema') " +
        "AND schema_name NOT LIKE 'pg\\_%' ORDER BY schema_name";

    public override string TablesSql =>
        "SELECT table_name, table_type FROM information_schema.tables WHERE table_schema = @schema ORDER BY table_name";

    public override string ColumnsSql =>
        "SELECT column_name, data_type FROM information_schema.columns WHERE table_schema = @schema AND table_name = @table ORDER BY ordinal_position";

    public override string CanWriteSql => "SELECT CASE WHEN has_table_privilege(@object, 'INSERT') THEN 1 ELSE 0 END";

    public override TimestampStorage ClassifyTimestamp(DbDataReader reader, int ordinal) =>
        reader.GetDataTypeName(ordinal) switch
        {
            "timestamp with time zone" or "timestamptz" => TimestampStorage.Utc,
            "timestamp without time zone" or "timestamp" or "date" => TimestampStorage.Unzoned,
            _ => TimestampStorage.Text,
        };
}
