using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Storage;

/// <summary>
/// Local SQLite database for workspaces, history, settings and protected secrets (section 14.1).
/// Uses WAL journaling; every write runs in a transaction. Schema changes are versioned migrations.
/// </summary>
public sealed class SqliteDatabase
{
    private static readonly string[] Migrations =
    [
        // 1: initial schema
        """
        CREATE TABLE workspaces (
            id              TEXT PRIMARY KEY,
            name            TEXT NOT NULL,
            description     TEXT NULL,
            source_count    INTEGER NOT NULL DEFAULT 0,
            created_at      TEXT NOT NULL,
            updated_at      TEXT NOT NULL,
            last_opened_at  TEXT NULL,
            document        TEXT NOT NULL
        );
        CREATE TABLE query_history (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            workspace_id  TEXT NOT NULL,
            query_json    TEXT NOT NULL,
            executed_at   TEXT NOT NULL
        );
        CREATE INDEX ix_query_history_workspace ON query_history (workspace_id, id DESC);
        CREATE TABLE recent_items (
            kind          INTEGER NOT NULL,
            value         TEXT NOT NULL,
            display_name  TEXT NOT NULL,
            opened_at     TEXT NOT NULL,
            PRIMARY KEY (kind, value)
        );
        CREATE TABLE settings (
            key    TEXT PRIMARY KEY,
            value  TEXT NOT NULL
        );
        CREATE TABLE secrets (
            reference        TEXT PRIMARY KEY,
            protected_value  BLOB NOT NULL,
            created_at       TEXT NOT NULL
        );
        """,

        // 2: SSH/SFTP connections
        """
        CREATE TABLE remote_profiles (
            id        TEXT PRIMARY KEY,
            name      TEXT NOT NULL,
            document  TEXT NOT NULL
        );
        CREATE TABLE remote_locations (
            profile_id  TEXT NOT NULL REFERENCES remote_profiles (id) ON DELETE CASCADE,
            path        TEXT NOT NULL,
            favourite   INTEGER NOT NULL,
            visited_at  TEXT NOT NULL,
            PRIMARY KEY (profile_id, path)
        );
        CREATE TABLE trusted_hosts (
            host             TEXT NOT NULL,
            port             INTEGER NOT NULL,
            protected_entry  BLOB NOT NULL,
            PRIMARY KEY (host, port)
        );
        """,

        // 3: saved results of the log quality analysis
        """
        CREATE TABLE quality_snapshots (
            id            TEXT PRIMARY KEY,
            workspace_id  TEXT NOT NULL REFERENCES workspaces (id) ON DELETE CASCADE,
            name          TEXT NOT NULL,
            saved_at      TEXT NOT NULL,
            score         REAL NULL,
            grade         INTEGER NOT NULL,
            profile       TEXT NOT NULL,
            scope         TEXT NOT NULL,
            records       INTEGER NOT NULL,
            format        INTEGER NOT NULL,
            document      BLOB NOT NULL
        );
        CREATE INDEX ix_quality_snapshots_workspace ON quality_snapshots (workspace_id, saved_at DESC);
        """,
    ];

    private readonly string _connectionString;
    private readonly ILogger<SqliteDatabase> _logger;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public SqliteDatabase(string databasePath, ILogger<SqliteDatabase> logger)
    {
        DatabasePath = databasePath;
        _logger = logger;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
        }.ToString();
    }

    public string DatabasePath { get; }

    public async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken);
        return await OpenRawAsync(cancellationToken);
    }

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            return;
        }

        await _initLock.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
            {
                return;
            }

            var directory = Path.GetDirectoryName(DatabasePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using var connection = await OpenRawAsync(cancellationToken);
            await connection.ExecuteAsync("PRAGMA journal_mode = WAL;");
            await connection.ExecuteAsync("CREATE TABLE IF NOT EXISTS schema_version (version INTEGER NOT NULL);");
            var version = await connection.ExecuteScalarAsync<long?>("SELECT MAX(version) FROM schema_version;") ?? 0;

            for (var target = (int)version + 1; target <= Migrations.Length; target++)
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                await connection.ExecuteAsync(Migrations[target - 1], transaction: transaction);
                await connection.ExecuteAsync("INSERT INTO schema_version (version) VALUES (@target);", new { target }, transaction);
                await transaction.CommitAsync(cancellationToken);
                _logger.LogInformation("Applied database migration {Version}", target);
            }

            if (version > Migrations.Length)
            {
                throw new InvalidOperationException(
                    $"The local database was created by a newer version of Log Detective (schema {version}).");
            }

            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private async Task<SqliteConnection> OpenRawAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await connection.ExecuteAsync("PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;");
        return connection;
    }
}
