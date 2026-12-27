using System.Data.Common;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Sources;
using LogDetective.Domain.Sources;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Databases.SqlServer;

/// <summary>SQL Server log tables through Microsoft.Data.SqlClient (FR-016).</summary>
public sealed class SqlServerLogConnector(ISecretStore secrets, TimeProvider time, ILogger<SqlServerLogConnector> logger)
    : DatabaseLogConnector(SqlServerDialect.Instance, secrets, time, logger)
{
    public const string Id = "sqlserver";

    public override string ProviderId => Id;

    public override string DisplayName => "SQL Server";

    public override LogSourceType SourceType => LogSourceType.SqlServer;

    public override IReadOnlyList<SettingDescriptor> Settings { get; } = DatabaseSettings.For(sqlServer: true);

    public override LogSourceConfiguration CreateDefaultConfiguration() => LogSourceConfiguration.From(
        (DatabaseSettings.Host, "localhost"),
        (DatabaseSettings.AuthMode, DatabaseSettings.AuthWindows),
        (DatabaseSettings.Encryption, "mandatory"),
        (DatabaseSettings.Mode, DatabaseSettings.ModeTable),
        (DatabaseSettings.Schema, "dbo"),
        (DatabaseSettings.UnzonedTimestamps, "utc"),
        (DatabaseSettings.PageSize, "1000"));

    protected override LogSourceException TranslateError(DbException exception)
    {
        if (exception is not SqlException sql)
        {
            return new LogSourceException(SourceErrorCategory.Unknown, exception.Message, inner: exception);
        }

        return sql.Number switch
        {
            18456 or 18452 or 18486 or 18487 or 18488 => new(SourceErrorCategory.Authentication,
                "SQL Server rejected the login. Check the user name and password, or the Windows account.", inner: sql),
            4060 => new(SourceErrorCategory.Configuration, $"The database cannot be opened: {sql.Message}", inner: sql),
            229 or 230 or 262 or 297 or 300 => new(SourceErrorCategory.Authorization,
                $"The account is not allowed to read this data: {sql.Message}", inner: sql),
            208 or 207 => new(SourceErrorCategory.Configuration, $"{sql.Message} Check the table and the column mapping.", inner: sql),
            102 or 156 or 170 or 4145 => new(SourceErrorCategory.QuerySyntax, $"SQL syntax error: {sql.Message}", inner: sql),
            -2 => new(SourceErrorCategory.Timeout, "The query timed out. Narrow the time range or add an index on the timestamp column.", isRetryable: true, sql),
            1205 => new(SourceErrorCategory.SourceUnavailable, "The query was chosen as a deadlock victim. Try again.", isRetryable: true, sql),
            53 or 40 or -1 or 2 or 10060 or 10061 or 11001 => new(SourceErrorCategory.Connection,
                $"SQL Server could not be reached: {sql.Message}", isRetryable: true, sql),
            _ when sql.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase) => new(SourceErrorCategory.Connection,
                $"{sql.Message} If the server uses a self-signed certificate, enable 'Trust the server certificate' for this source.", inner: sql),
            _ => new(SourceErrorCategory.Unknown, sql.Message, isRetryable: sql.IsTransient, sql),
        };
    }
}
