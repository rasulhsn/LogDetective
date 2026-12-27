using System.Data;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Databases;
using LogDetective.Application.Sources;
using LogDetective.Infrastructure.WindowsEventLog;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace LogDetective.Integration.Tests;

public sealed class SqlServerTests : ConnectorContract
{
    private const string Variable = "LOGDETECTIVE_SQLSERVER";
    private readonly string _database = "logdetective_" + Guid.NewGuid().ToString("N")[..12];

    [SystemFact(Variable)]
    public Task Contract() => CheckAsync();

    protected override async Task<TestSystem> PrepareAsync()
    {
        var builder = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Variable));
        await ExecuteAsync(builder, $"CREATE DATABASE [{_database}]");
        var target = new SqlConnectionStringBuilder(builder.ConnectionString) { InitialCatalog = _database };
        await ExecuteAsync(target, "CREATE TABLE dbo.Logs (Id bigint PRIMARY KEY, [Created At] datetime2(3) NOT NULL, Level nvarchar(20), Service nvarchar(50), Message nvarchar(max), TraceId char(32) NULL)");
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds());
        var table = new DataTable();
        foreach (var (name, type) in new[] { ("Id", typeof(long)), ("Created At", typeof(DateTime)), ("Level", typeof(string)), ("Service", typeof(string)), ("Message", typeof(string)), ("TraceId", typeof(string)) })
        {
            table.Columns.Add(name, type);
        }

        foreach (var r in SampleRecord.Create(start))
        {
            table.Rows.Add(r.Id, r.Time.UtcDateTime, r.Level, r.Service, r.Message, (object?)r.TraceId ?? DBNull.Value);
        }

        await using (var connection = new SqlConnection(target.ConnectionString))
        {
            await connection.OpenAsync();
            using var copy = new SqlBulkCopy(connection) { DestinationTableName = "dbo.Logs" };
            await copy.WriteToServerAsync(table);
        }

        var configuration = LogSourceConfiguration.From(
            (DatabaseSettings.Host, builder.DataSource), (DatabaseSettings.Database, _database), (DatabaseSettings.Schema, "dbo"), (DatabaseSettings.Table, "Logs"),
            (DatabaseSettings.AuthMode, builder.IntegratedSecurity ? DatabaseSettings.AuthWindows : DatabaseSettings.AuthPassword), (DatabaseSettings.Username, builder.UserID),
            (DatabaseSettings.TrustServerCertificate, "true"), (DatabaseSettings.UnzonedTimestamps, "utc"), (DatabaseSettings.Mapping, Mapping("Created At", "Id", "Level", "Service", "Message", "TraceId")), (DatabaseSettings.MappingConfirmed, "true"));
        if (!builder.IntegratedSecurity)
        {
            configuration = configuration with { CredentialReference = await Secrets.StoreAsync(builder.Password, null, default) };
        }

        return new TestSystem("sqlserver", configuration, start.AddMinutes(-1), start.AddHours(1), SampleRecord.Count);
    }

    protected override async Task CleanUpAsync()
    {
        if (Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } connection)
        {
            SqlConnection.ClearAllPools();
            await ExecuteAsync(new SqlConnectionStringBuilder(connection), $"IF DB_ID('{_database}') IS NOT NULL BEGIN ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}] END");
        }
    }

    internal static string Mapping(string time, string id, string level, string service, string message, string trace) => new ColumnMapping(new Dictionary<string, string>
    {
        [ColumnMapping.Timestamp] = time, [ColumnMapping.RecordId] = id, [ColumnMapping.Severity] = level, [ColumnMapping.ServiceName] = service, [ColumnMapping.Body] = message, [ColumnMapping.TraceId] = trace,
    }).Serialize();

    private static async Task ExecuteAsync(SqlConnectionStringBuilder target, string sql)
    {
        await using var connection = new SqlConnection(target.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class PostgreSqlTests : ConnectorContract
{
    private const string Variable = "LOGDETECTIVE_POSTGRES";
    private readonly string _table = "logs_" + Guid.NewGuid().ToString("N")[..12];

    [SystemFact(Variable)]
    public Task Contract() => CheckAsync();

    protected override async Task<TestSystem> PrepareAsync()
    {
        var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Variable));
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE TABLE public.{_table} (id bigint PRIMARY KEY, \"Created At\" timestamptz NOT NULL, level text, service text, message text, trace_id text)", connection))
        {
            await create.ExecuteNonQueryAsync();
        }

        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds());
        await using (var writer = await connection.BeginBinaryImportAsync($"COPY public.{_table} FROM STDIN (FORMAT BINARY)"))
        {
            foreach (var r in SampleRecord.Create(start))
            {
                await writer.StartRowAsync();
                await writer.WriteAsync(r.Id);
                await writer.WriteAsync(r.Time.UtcDateTime);
                await writer.WriteAsync(r.Level);
                await writer.WriteAsync(r.Service);
                await writer.WriteAsync(r.Message);
                if (r.TraceId is null)
                {
                    await writer.WriteNullAsync();
                }
                else
                {
                    await writer.WriteAsync(r.TraceId);
                }
            }

            await writer.CompleteAsync();
        }

        var configuration = LogSourceConfiguration.From(
            (DatabaseSettings.Host, builder.Host!), (DatabaseSettings.Port, builder.Port.ToString()), (DatabaseSettings.Database, builder.Database!), (DatabaseSettings.Username, builder.Username!),
            (DatabaseSettings.Encryption, "prefer"), (DatabaseSettings.Schema, "public"), (DatabaseSettings.Table, _table),
            (DatabaseSettings.Mapping, SqlServerTests.Mapping("Created At", "id", "level", "service", "message", "trace_id")), (DatabaseSettings.MappingConfirmed, "true")) with
        {
            CredentialReference = await Secrets.StoreAsync(builder.Password ?? string.Empty, null, default),
        };
        return new TestSystem("postgresql", configuration, start.AddMinutes(-1), start.AddHours(1), SampleRecord.Count);
    }

    protected override async Task CleanUpAsync()
    {
        if (Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } text)
        {
            await using var connection = new NpgsqlConnection(text);
            await connection.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP TABLE IF EXISTS public.{_table}", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }
}

public abstract class ElasticsearchContract(string variable) : ConnectorContract
{
    private readonly string _index = "logdetective-" + Guid.NewGuid().ToString("N")[..12];

    private Uri Address => new(Environment.GetEnvironmentVariable(variable)!.TrimEnd('/') + "/");

    protected override async Task<TestSystem> PrepareAsync()
    {
        using var client = new HttpClient { BaseAddress = Address };
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds());
        var body = new StringBuilder();
        foreach (var r in SampleRecord.Create(start))
        {
            body.Append("{\"index\":{}}\n").Append(JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["@timestamp"] = r.Time.UtcDateTime.ToString("O"), ["level"] = r.Level, ["service"] = new { name = r.Service }, ["message"] = r.Message, ["trace"] = r.TraceId is null ? null : new { id = r.TraceId },
            })).Append('\n');
        }

        using var response = await client.PostAsync($"{_index}/_bulk?refresh=true", new StringContent(body.ToString(), Encoding.UTF8, "application/x-ndjson"));
        response.EnsureSuccessStatusCode();
        Assert.False((await response.Content.ReadFromJsonAsync<JsonObject>())!["errors"]!.GetValue<bool>());
        return new TestSystem("elasticsearch", LogSourceConfiguration.From(("baseUrl", Address.ToString()), ("index", _index), ("timestampField", "@timestamp"), ("usePit", "true")),
            start.AddMinutes(-1), start.AddHours(1), SampleRecord.Count);
    }

    protected override async Task CleanUpAsync()
    {
        if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 })
        {
            using var client = new HttpClient { BaseAddress = Address };
            (await client.DeleteAsync(_index)).Dispose();
        }
    }
}

public sealed class ElasticsearchTests() : ElasticsearchContract("LOGDETECTIVE_ELASTICSEARCH")
{
    [SystemFact("LOGDETECTIVE_ELASTICSEARCH")]
    public Task Contract() => CheckAsync();
}

public sealed class OpenSearchTests() : ElasticsearchContract("LOGDETECTIVE_OPENSEARCH")
{
    [SystemFact("LOGDETECTIVE_OPENSEARCH")]
    public Task Contract() => CheckAsync();
}

public sealed class LokiTests : ConnectorContract
{
    private const string Variable = "LOGDETECTIVE_LOKI";

    [SystemFact(Variable)]
    public Task Contract() => CheckAsync();

    protected override async Task<TestSystem> PrepareAsync()
    {
        var address = Environment.GetEnvironmentVariable(Variable)!.TrimEnd('/') + "/";
        using var client = new HttpClient { BaseAddress = new Uri(address) };
        var run = Guid.NewGuid().ToString("N");
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(-20).ToUnixTimeSeconds());
        var streams = SampleRecord.Create(start).GroupBy(r => (r.Service, r.Level)).Select(g => new
        {
            stream = new Dictionary<string, string> { ["run"] = run, ["service_name"] = g.Key.Service, ["level"] = g.Key.Level },
            values = g.Select(r => new[] { (r.Time.ToUnixTimeMilliseconds() * 1_000_000).ToString(), JsonSerializer.Serialize(new Dictionary<string, string?> { ["message"] = r.Message, ["traceId"] = r.TraceId }) }),
        });
        using var response = await client.PostAsJsonAsync("loki/api/v1/push", new { streams });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return new TestSystem("loki", LogSourceConfiguration.From(("baseUrl", address), ("selector", $"{{run=\"{run}\"}}")), start.AddMinutes(-1), start.AddMinutes(15), SampleRecord.Count);
    }
}

/// <summary>Reads containers that write a fixed text, started by tests/environments/docker-compose.yml.</summary>
public sealed class DockerTests : ConnectorContract
{
    private const string Variable = "LOGDETECTIVE_DOCKER";

    [SystemFact(Variable)]
    public Task Contract() => CheckAsync();

    protected override Task<TestSystem> PrepareAsync() => Task.FromResult(new TestSystem("docker",
        LogSourceConfiguration.From(("endpoint", Environment.GetEnvironmentVariable("DOCKER_HOST") ?? "npipe:////./pipe/docker_engine"), ("containers", Environment.GetEnvironmentVariable(Variable)!), ("stdout", "true"), ("stderr", "true")),
        DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow, 300));
}

/// <summary>Reads the pod of tests/environments/kubernetes.yaml through "kubectl proxy".</summary>
public sealed class KubernetesTests : ConnectorContract
{
    private const string Variable = "LOGDETECTIVE_KUBERNETES";

    [SystemFact(Variable)]
    public Task Contract() => CheckAsync();

    protected override Task<TestSystem> PrepareAsync() => Task.FromResult(new TestSystem("kubernetes",
        LogSourceConfiguration.From(("baseUrl", Environment.GetEnvironmentVariable(Variable)!), ("namespace", "default"), ("selector", "app=logdetective-emitter")),
        DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow, 300));
}

/// <summary>The real event log of this computer. Nothing is written; a fixed period of the past is read.</summary>
public sealed class EventLogTests : ConnectorContract
{
    private const string Variable = "LOGDETECTIVE_EVENTLOG";

    [SystemFact(Variable)]
    public Task Contract() => CheckAsync();

    protected override Task<TestSystem> PrepareAsync()
    {
        var end = DateTimeOffset.UtcNow.AddMinutes(-1);
        return Task.FromResult(new TestSystem(EventLogSettings.ProviderId, LogSourceConfiguration.From((EventLogSettings.Channel, Environment.GetEnvironmentVariable(Variable)!)), end.AddDays(-2), end, null));
    }
}
