using System.Data.Common;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Sources;
using LogDetective.Domain.Sources;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace LogDetective.Infrastructure.Databases.PostgreSql;

/// <summary>PostgreSQL log tables through Npgsql (FR-017).</summary>
public sealed class PostgreSqlLogConnector(ISecretStore secrets, TimeProvider time, ILogger<PostgreSqlLogConnector> logger)
    : DatabaseLogConnector(PostgreSqlDialect.Instance, secrets, time, logger)
{
    public const string Id = "postgresql";

    public override string ProviderId => Id;

    public override string DisplayName => "PostgreSQL";

    public override LogSourceType SourceType => LogSourceType.PostgreSql;

    public override IReadOnlyList<SettingDescriptor> Settings { get; } = DatabaseSettings.For(sqlServer: false);

    public override LogSourceConfiguration CreateDefaultConfiguration() => LogSourceConfiguration.From(
        (DatabaseSettings.Host, "localhost"),
        (DatabaseSettings.Port, "5432"),
        (DatabaseSettings.Encryption, "prefer"),
        (DatabaseSettings.Mode, DatabaseSettings.ModeTable),
        (DatabaseSettings.Schema, "public"),
        (DatabaseSettings.UnzonedTimestamps, "utc"),
        (DatabaseSettings.PageSize, "1000"));

    protected override LogSourceException TranslateError(DbException exception)
    {
        if (exception is PostgresException pg)
        {
            var message = pg.MessageText;
            return pg.SqlState switch
            {
                "28P01" or "28000" => new(SourceErrorCategory.Authentication, "PostgreSQL rejected the login. Check the user name and password.", inner: pg),
                "3D000" => new(SourceErrorCategory.Configuration, $"The database does not exist: {message}", inner: pg),
                "42501" => new(SourceErrorCategory.Authorization, $"The account is not allowed to read this data: {message}", inner: pg),
                "42P01" or "42703" or "3F000" => new(SourceErrorCategory.Configuration, $"{message}. Check the table and the column mapping.", inner: pg),
                "25006" => new(SourceErrorCategory.UnsupportedQuery, "The query tried to modify data, which is never allowed.", inner: pg),
                "57014" => new(SourceErrorCategory.Timeout, "The query timed out. Narrow the time range or add an index on the timestamp column.", isRetryable: true, pg),
                "53300" => new(SourceErrorCategory.RateLimit, "The server has too many connections. Try again later.", isRetryable: true, pg),
                var state when state.StartsWith("42", StringComparison.Ordinal) => new(SourceErrorCategory.QuerySyntax, $"SQL error: {message}", inner: pg),
                var state when state.StartsWith("08", StringComparison.Ordinal) => new(SourceErrorCategory.Connection, $"Connection error: {message}", isRetryable: true, pg),
                _ => new(SourceErrorCategory.Unknown, message, isRetryable: pg.IsTransient, pg),
            };
        }

        if (exception is NpgsqlException npgsql)
        {
            var timeout = npgsql.InnerException is TimeoutException;
            return new LogSourceException(
                timeout ? SourceErrorCategory.Timeout : SourceErrorCategory.Connection,
                timeout ? "PostgreSQL did not answer in time." : $"PostgreSQL could not be reached: {npgsql.Message}",
                isRetryable: true,
                npgsql);
        }

        return new LogSourceException(SourceErrorCategory.Unknown, exception.Message, inner: exception);
    }
}
