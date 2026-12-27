using System.Data;
using System.Data.Common;
using LogDetective.Domain.Sources;
using Microsoft.Data.SqlClient;

namespace LogDetective.Infrastructure.Databases.SqlServer;

public sealed class SqlServerDialect : DatabaseDialect
{
    public static readonly SqlServerDialect Instance = new();

    public override string Name => "SQL Server";

    public override string DefaultSchema => "dbo";

    public override string Quote(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";

    public override string AsText(string expression) => $"CAST({expression} AS nvarchar(max))";

    public override string LikeIgnoreCase(string textExpression, string parameter) =>
        $"LOWER({textExpression}) LIKE {parameter} ESCAPE '\\'";

    public override string LikeMatchCase(string textExpression, string parameter) =>
        $"{textExpression} COLLATE Latin1_General_100_BIN2 LIKE {parameter} ESCAPE '\\'";

    public override string Page(string select, string orderBy, string takeParameter, string? skipParameter) =>
        $"{select} ORDER BY {orderBy} OFFSET {skipParameter ?? "0"} ROWS FETCH NEXT {takeParameter} ROWS ONLY";

    public override void SetParameter(DbParameter parameter, object value)
    {
        parameter.Value = value;
        parameter.DbType = value switch
        {
            DateTime => DbType.DateTime2,
            DateTimeOffset => DbType.DateTimeOffset,
            _ => parameter.DbType,
        };
    }

    public override string EscapeLike(string text) => base.EscapeLike(text).Replace("[", "\\[", StringComparison.Ordinal);

    public override DbConnection CreateConnection(LogSourceConfiguration configuration, string? password)
    {
        var host = configuration.Get(DatabaseSettings.Host) ?? "localhost";
        var port = configuration.Get(DatabaseSettings.Port);
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = port is null ? host : $"{host},{port}",
            InitialCatalog = configuration.Get(DatabaseSettings.Database) ?? string.Empty,
            ApplicationName = "Log Detective",
            ApplicationIntent = ApplicationIntent.ReadOnly,
            ConnectTimeout = Math.Clamp(configuration.GetInt(DatabaseSettings.ConnectTimeoutSeconds, 15), 1, 300),
            MaxPoolSize = 10,
            TrustServerCertificate = configuration.GetBool(DatabaseSettings.TrustServerCertificate),
            Encrypt = (configuration.Get(DatabaseSettings.Encryption) ?? "mandatory") switch
            {
                "optional" => SqlConnectionEncryptOption.Optional,
                "strict" => SqlConnectionEncryptOption.Strict,
                _ => SqlConnectionEncryptOption.Mandatory,
            },
        };

        if ((configuration.Get(DatabaseSettings.AuthMode) ?? DatabaseSettings.AuthWindows) == DatabaseSettings.AuthWindows)
        {
            builder.IntegratedSecurity = true;
        }
        else
        {
            builder.UserID = configuration.Get(DatabaseSettings.Username) ?? string.Empty;
            builder.Password = password ?? string.Empty;
        }

        return new SqlConnection(builder.ConnectionString);
    }

    public override async Task<DbTransaction> BeginReadOnlyAsync(DbConnection connection, CancellationToken cancellationToken) =>
        // SQL Server has no read-only transaction: the transaction is always rolled back instead.
        await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

    public override string VersionSql => "SELECT @@VERSION";

    public override string SchemasSql => "SELECT name FROM sys.schemas WHERE principal_id < 16384 AND name NOT IN ('sys','INFORMATION_SCHEMA','guest') ORDER BY name";

    public override string TablesSql =>
        "SELECT TABLE_NAME, TABLE_TYPE FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = @schema ORDER BY TABLE_NAME";

    public override string ColumnsSql =>
        "SELECT COLUMN_NAME, DATA_TYPE FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = @schema AND TABLE_NAME = @table ORDER BY ORDINAL_POSITION";

    public override string CanWriteSql => "SELECT HAS_PERMS_BY_NAME(@object, 'OBJECT', 'INSERT')";

    public override TimestampStorage ClassifyTimestamp(DbDataReader reader, int ordinal)
    {
        var type = reader.GetFieldType(ordinal);
        if (type == typeof(DateTimeOffset))
        {
            return TimestampStorage.Offset;
        }

        return type == typeof(DateTime) ? TimestampStorage.Unzoned : TimestampStorage.Text;
    }
}
