# Test systems for the connectors

`tests/LogDetective.Integration.Tests` runs the same checks against every kind of source: about 40 searches must give
exactly the records that filtering on this machine gives, also with small pages and through LDQL, and a second source
that cannot be reached must not affect the result. A test whose variable is not set is skipped.

| Source | Variable | Value for the systems below |
|---|---|---|
| SQL Server | `LOGDETECTIVE_SQLSERVER` | `Server=127.0.0.1,21433;User ID=sa;Password=LogDetective-Test-1;TrustServerCertificate=true` |
| PostgreSQL | `LOGDETECTIVE_POSTGRES` | `Host=127.0.0.1;Port=25432;Username=postgres;Password=LogDetective-Test-1;Database=postgres` |
| Loki | `LOGDETECTIVE_LOKI` | `http://127.0.0.1:23100` |
| Elasticsearch | `LOGDETECTIVE_ELASTICSEARCH` | `http://127.0.0.1:29200` |
| OpenSearch | `LOGDETECTIVE_OPENSEARCH` | `http://127.0.0.1:29201` |
| Docker | `LOGDETECTIVE_DOCKER` | `logdetective-emitter` |
| Kubernetes | `LOGDETECTIVE_KUBERNETES` | `http://localhost:8001` (see `kubernetes.yaml`) |
| Windows Event Log | `LOGDETECTIVE_EVENTLOG` | `Application` (reads the last two days, writes nothing) |

Start the systems with `docker compose up -d --wait` in this folder and remove them with `docker compose down -v`. All of
them together need about 5 GB of memory; name single services to start fewer.

SQL Server LocalDB works too: `sqllocaldb create LogDetectiveTests -s` and
`Server=(localdb)\LogDetectiveTests;Integrated Security=true;TrustServerCertificate=true`.

The tests create their own database, table, index or stream and remove it afterwards, except in Loki, where old data
expires. Give them only servers that are meant for tests.
