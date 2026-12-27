using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Search;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Databases.Mapping;
using LogDetective.Infrastructure.Databases.QueryExecution;
using LogDetective.Infrastructure.Files.Parsing;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Databases;

/// <summary>
/// Shared implementation of the SQL Server and PostgreSQL connectors (FR-016..025): schema discovery, column
/// mapping, parameterized queries with keyset pagination, cancellation propagated to the database command, and a
/// transaction that can never persist changes.
/// </summary>
public abstract class DatabaseLogConnector(
    DatabaseDialect dialect,
    ISecretStore secrets,
    TimeProvider time,
    ILogger logger) : ILogSourceConnector, IConfigurableConnector, IConnectorDiscovery
{
    private const int MaxPageSize = 10_000;

    public abstract string ProviderId { get; }

    public abstract string DisplayName { get; }

    public abstract LogSourceType SourceType { get; }

    protected DatabaseDialect Dialect => dialect;

    public LogSourceCapabilities Capabilities { get; } = new()
    {
        SupportsPagination = true,
        SupportsServerSideFiltering = true,
        SupportsFullTextSearch = true,
        SupportsTimeFiltering = true,
        SupportsSeverityFiltering = true,
        SupportsFieldDiscovery = true,
        SupportsStableOrdering = true,
        DefaultLookback = TimeSpan.FromHours(24),
        ServerSideFilterFields = new HashSet<string> { WellKnownFields.TraceId, WellKnownFields.CorrelationId, WellKnownFields.SpanId },
    };

    public string? SecurityNotice =>
        "Use a database account that can only read the log table. Log Detective never modifies data and runs every query " +
        "in a transaction that cannot be committed, but database permissions are the real protection.";

    public abstract IReadOnlyList<SettingDescriptor> Settings { get; }

    public abstract LogSourceConfiguration CreateDefaultConfiguration();

    public IReadOnlyList<string> ValidateConfiguration(LogSourceConfiguration configuration) => Validate(configuration, requireMapping: true);

    public async Task<ConnectionTestResult> TestConnectionAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var errors = Validate(configuration, requireMapping: false);
        if (errors.Count > 0)
        {
            return ConnectionTestResult.Failed(string.Join(" ", errors), stopwatch.Elapsed);
        }

        try
        {
            await using var connection = await OpenAsync(configuration, cancellationToken);
            var version = await ScalarAsync(connection, null, dialect.VersionSql, [], cancellationToken);
            var message = new StringBuilder($"Connected to {FirstLine(version)}.");
            if (HasSource(configuration))
            {
                await using var transaction = await dialect.BeginReadOnlyAsync(connection, cancellationToken);
                var columns = await ProbeAsync(connection, transaction, SourceSql(configuration), cancellationToken);
                message.Append(CultureInfo.InvariantCulture, $" The log data is readable ({columns.Count} columns).");
                await transaction.RollbackAsync(cancellationToken);

                if (configuration.Get(DatabaseSettings.Mode) != DatabaseSettings.ModeQuery &&
                    await CanWriteAsync(connection, configuration, cancellationToken))
                {
                    message.Append(" Warning: this account can also write to the table. A read-only account is recommended.");
                }
            }

            return ConnectionTestResult.Ok(message.ToString(), stopwatch.Elapsed);
        }
        catch (LogSourceException ex)
        {
            return ConnectionTestResult.Failed(ex.Message, stopwatch.Elapsed);
        }
        catch (DbException ex)
        {
            return ConnectionTestResult.Failed(Translate(ex, cancellationToken).Message, stopwatch.Elapsed);
        }
    }

    public async Task<LogSourceMetadata> GetMetadataAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var mapping = ColumnMapping.Parse(configuration.Get(DatabaseSettings.Mapping));
        var properties = new Dictionary<string, string>
        {
            ["Source"] = configuration.Get(DatabaseSettings.Mode) == DatabaseSettings.ModeQuery
                ? "Custom read-only query"
                : dialect.QualifiedName(configuration.Get(DatabaseSettings.Schema), configuration.Get(DatabaseSettings.Table) ?? "?"),
            ["Paging"] = mapping[ColumnMapping.RecordId] is { } id
                ? $"Keyset on {mapping[ColumnMapping.Timestamp]} + {id}"
                : "Offset (map a unique ID column for faster, stable paging)",
            ["Mapping"] = mapping.ColumnsByField.Count == 0
                ? "Not configured"
                : string.Join(", ", mapping.ColumnsByField.Select(p => $"{p.Value} → {p.Key}")),
            ["Mapping confirmed"] = configuration.GetBool(DatabaseSettings.MappingConfirmed) ? "Yes" : "No — searches are blocked until it is",
            ["Transactions"] = dialect is PostgreSql.PostgreSqlDialect ? "READ ONLY" : "Always rolled back",
        };

        var fields = new List<SourceField>();
        try
        {
            await using var connection = await OpenAsync(configuration, cancellationToken);
            properties["Server"] = FirstLine(await ScalarAsync(connection, null, dialect.VersionSql, [], cancellationToken));
            if (HasSource(configuration))
            {
                await using var transaction = await dialect.BeginReadOnlyAsync(connection, cancellationToken);
                var columns = await ProbeAsync(connection, transaction, SourceSql(configuration), cancellationToken);
                await transaction.RollbackAsync(cancellationToken);
                var byColumn = mapping.ColumnsByField.ToLookup(p => p.Value, p => p.Key, StringComparer.OrdinalIgnoreCase);
                fields.AddRange(columns.Select(c => new SourceField(c.Name, c.TypeName, byColumn[c.Name].FirstOrDefault())));
            }
        }
        catch (DbException ex)
        {
            throw Translate(ex, cancellationToken);
        }

        return new LogSourceMetadata { Fields = fields, Properties = properties };
    }

    public async Task<IReadOnlyList<SettingOption>> DiscoverAsync(string settingKey, LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await OpenAsync(configuration, cancellationToken);
            switch (settingKey)
            {
                case DatabaseSettings.Schema:
                    return (await RowsAsync(connection, dialect.SchemasSql, [], cancellationToken))
                        .Select(r => new SettingOption(r[0], r[0])).ToList();
                case DatabaseSettings.Table:
                    var schema = configuration.Get(DatabaseSettings.Schema) ?? dialect.DefaultSchema;
                    return (await RowsAsync(connection, dialect.TablesSql, [new("@schema", schema)], cancellationToken))
                        .Select(r => new SettingOption(r[0], r[0], r[1].Contains("VIEW", StringComparison.OrdinalIgnoreCase) ? "view" : "table"))
                        .ToList();
                default:
                    return [];
            }
        }
        catch (DbException ex)
        {
            throw Translate(ex, cancellationToken);
        }
    }

    public async Task<IReadOnlyList<DiscoveredColumn>> DiscoverColumnsAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!HasSource(configuration))
        {
            throw new LogSourceException(SourceErrorCategory.Configuration, "Choose a table or enter a custom query first.");
        }

        try
        {
            await using var connection = await OpenAsync(configuration, cancellationToken);
            await using var transaction = await dialect.BeginReadOnlyAsync(connection, cancellationToken);
            var columns = await ProbeAsync(connection, transaction, SourceSql(configuration), cancellationToken);
            await transaction.RollbackAsync(cancellationToken);
            return ColumnMapping.Suggest(columns.Select(c => (c.Name, c.TypeName)).ToList());
        }
        catch (DbException ex)
        {
            throw Translate(ex, cancellationToken);
        }
    }

    public async IAsyncEnumerable<LogEntry> QueryAsync(
        string sourceId,
        LogSourceConfiguration configuration,
        LogQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var errors = ValidateConfiguration(configuration);
        if (errors.Count > 0)
        {
            throw new LogSourceException(SourceErrorCategory.Configuration, string.Join(" ", errors));
        }

        var mapping = ColumnMapping.Parse(configuration.Get(DatabaseSettings.Mapping));
        var custom = configuration.Get(DatabaseSettings.Mode) == DatabaseSettings.ModeQuery;
        var source = !string.IsNullOrWhiteSpace(query.NativeQuery) ? Wrap(query.NativeQuery) : SourceSql(configuration);
        if (!string.IsNullOrWhiteSpace(query.NativeQuery) && ReadOnlySqlValidator.Validate(query.NativeQuery) is { Count: > 0 } nativeErrors)
        {
            throw new LogSourceException(SourceErrorCategory.QuerySyntax, string.Join(" ", nativeErrors));
        }

        var assumeUtc = configuration.Get(DatabaseSettings.UnzonedTimestamps) != "local";
        var pageSize = Math.Clamp(configuration.GetInt(DatabaseSettings.PageSize, 1000), 1, MaxPageSize);
        var context = new PageContext(sourceId, mapping, assumeUtc, time.GetUtcNow(),
            custom || query.NativeQuery is not null ? "custom query" : configuration.Get(DatabaseSettings.Table) ?? "?");

        DbConnection? connection = null;
        DbTransaction? transaction = null;
        try
        {
            try
            {
                connection = await OpenAsync(configuration, cancellationToken);
                transaction = await dialect.BeginReadOnlyAsync(connection, cancellationToken);
                var columns = await ProbeAsync(connection, transaction, source, cancellationToken);
                context.Bind(columns, dialect);
            }
            catch (DbException ex)
            {
                throw Translate(ex, cancellationToken);
            }

            var verify = LocalQueryFilter.Compile(new LogQuery
            {
                SearchText = query.SearchText,
                CaseSensitive = query.CaseSensitive,
                SearchMode = query.SearchMode,
                CorrelationValue = query.CorrelationValue,
                Severities = query.Severities,
                From = context.TimestampStorage == TimestampStorage.Text ? query.From : null,
                To = context.TimestampStorage == TimestampStorage.Text ? query.To : null,
            });

            KeysetCursor? after = null;
            long skip = 0;
            var emitted = 0;
            while (emitted < query.MaxResults)
            {
                var built = DatabaseQueryBuilder.Build(new DatabaseQueryRequest
                {
                    Dialect = dialect,
                    Source = source,
                    Mapping = mapping,
                    TextColumns = context.TextColumns,
                    TimestampStorage = context.TimestampStorage,
                    AssumeUtc = assumeUtc,
                    Query = query,
                    Take = pageSize,
                    After = after,
                    Skip = skip,
                });

                var page = await ReadPageAsync(connection!, transaction!, built, context, query.Timeout, cancellationToken);
                foreach (var entry in page.Entries)
                {
                    if (verify.Matches(entry))
                    {
                        emitted++;
                        yield return entry;
                    }
                }

                if (page.Rows < pageSize)
                {
                    yield break;
                }

                if (context.IdOrdinal is not null)
                {
                    if (page.LastTimestamp is null || page.LastId is null)
                    {
                        yield break;
                    }

                    after = new KeysetCursor(page.LastTimestamp, page.LastId);
                }
                else
                {
                    skip += page.Rows;
                }
            }
        }
        finally
        {
            if (transaction is not null)
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                catch (Exception ex) when (ex is DbException or InvalidOperationException)
                {
                    logger.LogDebug(ex, "Rollback of read-only transaction failed");
                }

                await transaction.DisposeAsync();
            }

            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
        }
    }

    /// <summary>Maps a provider error to a category and a message the user can act on (section 20.2).</summary>
    protected abstract LogSourceException TranslateError(DbException exception);

    private LogSourceException Translate(DbException exception, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        var translated = TranslateError(exception);
        logger.LogInformation("{Database} error ({Category})", dialect.Name, translated.Category);
        return translated;
    }

    private IReadOnlyList<string> Validate(LogSourceConfiguration configuration, bool requireMapping)
    {
        var errors = new List<string>();
        if (configuration.Get(DatabaseSettings.Host) is null)
        {
            errors.Add("The server is required.");
        }

        if (configuration.Get(DatabaseSettings.Database) is null)
        {
            errors.Add("The database is required.");
        }

        var passwordAuth = SourceType == LogSourceType.PostgreSql ||
                           configuration.Get(DatabaseSettings.AuthMode) == DatabaseSettings.AuthPassword;
        if (passwordAuth && configuration.Get(DatabaseSettings.Username) is null)
        {
            errors.Add("The user name is required.");
        }

        if (passwordAuth && configuration.CredentialReference is null)
        {
            errors.Add("The password has not been entered.");
        }

        if (configuration.Get(DatabaseSettings.Mode) == DatabaseSettings.ModeQuery)
        {
            errors.AddRange(ReadOnlySqlValidator.Validate(configuration.Get(DatabaseSettings.CustomQuery)));
        }
        else if (requireMapping && configuration.Get(DatabaseSettings.Table) is null)
        {
            errors.Add("Choose the table or view that contains the logs.");
        }

        if (requireMapping)
        {
            errors.AddRange(ColumnMapping.Parse(configuration.Get(DatabaseSettings.Mapping)).Validate());
            if (!configuration.GetBool(DatabaseSettings.MappingConfirmed))
            {
                errors.Add("Confirm the column mapping before searching.");
            }
        }

        return errors;
    }

    private async Task<DbConnection> OpenAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        string? password = null;
        if (configuration.CredentialReference is { } reference)
        {
            password = await secrets.GetAsync(reference, cancellationToken);
        }

        var connection = dialect.CreateConnection(configuration, password);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch (DbException ex)
        {
            await connection.DisposeAsync();
            throw Translate(ex, cancellationToken);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task<PageResult> ReadPageAsync(
        DbConnection connection,
        DbTransaction transaction,
        BuiltQuery built,
        PageContext context,
        TimeSpan? timeout,
        CancellationToken cancellationToken)
    {
        var entries = new List<LogEntry>();
        object? lastTimestamp = null;
        object? lastId = null;
        var rows = 0;
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = built.Sql;
            command.CommandTimeout = timeout is { } t ? (int)Math.Clamp(t.TotalSeconds, 1, int.MaxValue) : 0;
            foreach (var (name, value) in built.Parameters)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                dialect.SetParameter(parameter, value);
                command.Parameters.Add(parameter);
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows++;
                lastTimestamp = reader.IsDBNull(context.TimestampOrdinal) ? null : reader.GetValue(context.TimestampOrdinal);
                lastId = context.IdOrdinal is { } idOrdinal && !reader.IsDBNull(idOrdinal) ? reader.GetValue(idOrdinal) : null;
                entries.Add(context.Map(reader, rows));
            }
        }
        catch (DbException ex)
        {
            throw Translate(ex, cancellationToken);
        }

        return new PageResult(entries, rows, lastTimestamp, lastId);
    }

    private async Task<IReadOnlyList<ColumnInfo>> ProbeAsync(DbConnection connection, DbTransaction transaction, string source, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = DatabaseQueryBuilder.Probe(dialect, source);
        command.CommandTimeout = 60;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var columns = new List<ColumnInfo>(reader.FieldCount);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            columns.Add(new ColumnInfo(reader.GetName(i), reader.GetDataTypeName(i), reader.GetFieldType(i), dialect.ClassifyTimestamp(reader, i)));
        }

        return columns;
    }

    private async Task<bool> CanWriteAsync(DbConnection connection, LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        try
        {
            var name = dialect.QualifiedName(configuration.Get(DatabaseSettings.Schema), configuration.Get(DatabaseSettings.Table)!);
            var value = await ScalarAsync(connection, null, dialect.CanWriteSql, [new("@object", name)], cancellationToken);
            return value == "1";
        }
        catch (DbException ex)
        {
            logger.LogDebug(ex, "Write permission check failed");
            return false;
        }
    }

    private async Task<string?> ScalarAsync(DbConnection connection, DbTransaction? transaction, string sql, IReadOnlyList<KeyValuePair<string, object>> parameters, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.CommandTimeout = 30;
        AddParameters(command, parameters);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private async Task<List<string[]>> RowsAsync(DbConnection connection, string sql, IReadOnlyList<KeyValuePair<string, object>> parameters, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 30;
        AddParameters(command, parameters);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<string[]>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new string[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? string.Empty : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? string.Empty;
            }

            rows.Add(row);
        }

        return rows;
    }

    private void AddParameters(DbCommand command, IReadOnlyList<KeyValuePair<string, object>> parameters)
    {
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            dialect.SetParameter(parameter, value);
            command.Parameters.Add(parameter);
        }
    }

    private static bool HasSource(LogSourceConfiguration configuration) =>
        configuration.Get(DatabaseSettings.Mode) == DatabaseSettings.ModeQuery
            ? configuration.Get(DatabaseSettings.CustomQuery) is not null
            : configuration.Get(DatabaseSettings.Table) is not null;

    private string SourceSql(LogSourceConfiguration configuration) =>
        configuration.Get(DatabaseSettings.Mode) == DatabaseSettings.ModeQuery
            ? Wrap(configuration.Get(DatabaseSettings.CustomQuery)!)
            : dialect.QualifiedName(configuration.Get(DatabaseSettings.Schema), configuration.Get(DatabaseSettings.Table)!);

    private static string Wrap(string sql) => "(" + sql.Trim().TrimEnd(';') + "\n)";

    private static string FirstLine(string? text) => (text ?? "?").Split('\n')[0].Trim();

    private sealed record ColumnInfo(string Name, string TypeName, Type FieldType, TimestampStorage Storage);

    private sealed record PageResult(List<LogEntry> Entries, int Rows, object? LastTimestamp, object? LastId);

    /// <summary>Column positions and conversions for one query.</summary>
    private sealed class PageContext(string sourceId, ColumnMapping mapping, bool assumeUtc, DateTimeOffset observedAt, string sourceName)
    {
        private readonly Dictionary<string, int> _ordinals = new(StringComparer.OrdinalIgnoreCase);
        private IReadOnlyList<ColumnInfo> _columns = [];
        private Dictionary<string, object?> _resource = [];
        private long _sequence;

        public int TimestampOrdinal { get; private set; }

        public int? IdOrdinal { get; private set; }

        public TimestampStorage TimestampStorage { get; private set; }

        public IReadOnlyList<string> TextColumns { get; private set; } = [];

        public void Bind(IReadOnlyList<ColumnInfo> columns, DatabaseDialect dialect)
        {
            _columns = columns;
            for (var i = 0; i < columns.Count; i++)
            {
                _ordinals.TryAdd(columns[i].Name, i);
            }

            var missing = mapping.ColumnsByField.Values.Where(c => !_ordinals.ContainsKey(c)).ToList();
            if (missing.Count > 0)
            {
                throw new LogSourceException(SourceErrorCategory.Configuration,
                    $"Mapped column(s) not found: {string.Join(", ", missing)}. Update the column mapping.");
            }

            TimestampOrdinal = _ordinals[mapping[ColumnMapping.Timestamp]!];
            TimestampStorage = columns[TimestampOrdinal].Storage;
            IdOrdinal = mapping[ColumnMapping.RecordId] is { } id ? _ordinals[id] : null;
            TextColumns = columns.Where(c => c.FieldType == typeof(string)).Select(c => c.Name).ToList();
            _resource = new Dictionary<string, object?> { ["db.system"] = dialect.Name, ["db.source"] = sourceName };
        }

        public LogEntry Map(DbDataReader reader, int rowInPage)
        {
            _sequence++;
            string? Text(string field) =>
                mapping[field] is { } column && _ordinals.TryGetValue(column, out var i) && !reader.IsDBNull(i)
                    ? ToText(reader.GetValue(i))
                    : null;

            var timestamp = reader.IsDBNull(TimestampOrdinal) ? null : ToTimestamp(reader.GetValue(TimestampOrdinal));
            var severity = Text(ColumnMapping.Severity);
            var exceptionText = Text(ColumnMapping.Exception);
            var extracted = exceptionText is null ? null : ExceptionExtractor.Extract(exceptionText);
            var idText = IdOrdinal is { } idOrdinal && !reader.IsDBNull(idOrdinal) ? ToText(reader.GetValue(idOrdinal)) : null;

            var mappedColumns = new HashSet<string>(mapping.ColumnsByField.Values, StringComparer.OrdinalIgnoreCase);
            var attributes = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                for (var i = 0; i < _columns.Count; i++)
                {
                    var value = reader.IsDBNull(i) ? null : ToAttribute(reader.GetValue(i));
                    WriteJson(json, _columns[i].Name, value);
                    if (!mappedColumns.Contains(_columns[i].Name))
                    {
                        attributes.TryAdd(_columns[i].Name, value);
                    }
                }

                json.WriteEndObject();
            }

            return new LogEntry
            {
                RecordId = idText is null ? $"db:{observedAt.UtcTicks}:{_sequence}" : $"db:{idText}",
                OriginalRecordId = idText,
                SourceId = sourceId,
                Timestamp = timestamp,
                ObservedTimestamp = observedAt,
                SeverityText = severity,
                SeverityNumber = SeverityMapper.NumberFromText(severity),
                Body = Text(ColumnMapping.Body) ?? string.Empty,
                ExceptionType = Text(ColumnMapping.ExceptionType) ?? extracted?.Type,
                ExceptionMessage = Text(ColumnMapping.ExceptionMessage) ?? extracted?.Message,
                StackTrace = extracted?.StackTrace ?? (extracted is null ? exceptionText : null),
                TraceId = Text(ColumnMapping.TraceId),
                SpanId = Text(ColumnMapping.SpanId),
                CorrelationId = Text(ColumnMapping.CorrelationId),
                ServiceName = Text(ColumnMapping.ServiceName),
                HostName = Text(ColumnMapping.HostName),
                Environment = Text(ColumnMapping.Environment),
                Resource = _resource,
                Attributes = attributes,
                RawRecord = Encoding.UTF8.GetString(buffer.ToArray()),
            };
        }

        private DateTimeOffset? ToTimestamp(object value) => value switch
        {
            DateTimeOffset dto => dto,
            DateTime { Kind: DateTimeKind.Utc } utc => new DateTimeOffset(utc),
            DateTime dt when assumeUtc => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), TimeSpan.Zero),
            DateTime dt => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), TimeZoneInfo.Local.GetUtcOffset(dt)),
            string s when TimestampParser.TryParse(s, assumeUtc, out var parsed) => parsed,
            _ => null,
        };

        private static string? ToText(object value) => value switch
        {
            string s => s,
            DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
            byte[] bytes => $"<{bytes.Length} bytes>",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };

        private static object? ToAttribute(object value) => value switch
        {
            string or long or int or short or byte or bool or double or float or decimal => value,
            DateTime { Kind: DateTimeKind.Utc } utc => new DateTimeOffset(utc),
            DateTime dt => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), TimeSpan.Zero),
            DateTimeOffset => value,
            _ => ToText(value),
        };

        private static void WriteJson(Utf8JsonWriter json, string name, object? value)
        {
            switch (value)
            {
                case null: json.WriteNull(name); break;
                case string s: json.WriteString(name, s); break;
                case bool b: json.WriteBoolean(name, b); break;
                case long or int or short or byte: json.WriteNumber(name, Convert.ToInt64(value, CultureInfo.InvariantCulture)); break;
                case decimal m: json.WriteNumber(name, m); break;
                case double or float when double.IsFinite(Convert.ToDouble(value, CultureInfo.InvariantCulture)):
                    json.WriteNumber(name, Convert.ToDouble(value, CultureInfo.InvariantCulture));
                    break;
                case DateTimeOffset dto: json.WriteString(name, dto.ToString("O", CultureInfo.InvariantCulture)); break;
                default: json.WriteString(name, value.ToString()); break;
            }
        }
    }
}
