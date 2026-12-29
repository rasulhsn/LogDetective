# Sources

A source is a place that holds logs. Add one with **Sources › Add source** (**Ctrl+4**), fill in the form, press **Test
connection** and then **Save**. **Browse…** lists what the server offers: tables, indexes, labels, containers or channels.

![Sources](assets/screenshots/sources.png)

| Source | Search | Live tail | Without a time range |
|---|---|---|---|
| [Files](#files) | yes | yes | everything |
| [Remote files over SSH/SFTP](remote-files.md) | yes | yes | the end of every file |
| [SQL Server, PostgreSQL](#sql-server-and-postgresql) | yes | no | last 24 hours |
| [Grafana Loki](#grafana-loki) | yes | yes | last 24 hours |
| [Elasticsearch, OpenSearch](#elasticsearch-and-opensearch) | yes | no | last 24 hours |
| [Docker](#docker) | yes | yes | last 24 hours |
| [Kubernetes](#kubernetes) | yes | yes | last 24 hours |
| [OpenTelemetry](#opentelemetry) | recorded files | yes, OTLP over HTTP | everything |
| [Windows Event Log](#windows-event-log) | yes | yes | see the time range |

**Rules for all sources**

- Log Detective only reads. Still, use an account that *can* only read: that is the real protection.
- A source filters what it can. Every condition is then checked again on your computer, so a search means the same everywhere.
- Passwords and tokens are encrypted for your Windows account. They are never sent over plain HTTP to another computer.
- HTTP redirects are not followed. The message names the new address, which you can enter instead.

## Files

| Setting | Notes |
|---|---|
| Files and folders | One path per line. `.gz` and `.zip` are read without unpacking |
| Format | Automatic, a built-in format, a parser profile or the parser of a plugin |
| Encoding | Automatic, UTF-8, UTF-16 or Windows-1252 |
| Timestamps without zone are | As in the settings, local time or UTC |
| Record start pattern | Regular expression for the first line of a record, when records have several lines |
| Include rotated files | `app.log`, `app.log.1`, `app.log.2.gz` and `app-2026-12-04.log` are read as one log, oldest first |

Files over 8 MB get a search index while they are read. Later searches skip the parts that cannot match: in a 100 MB file, one
trace is found in about 20 ms instead of 2.5 s ([measurements](platform/benchmarks.md)). **Prepare search index** builds it in
advance. Archives and JSON arrays are not indexed.

## SQL Server and PostgreSQL

1. Enter server, database and login. SQL Server can also use your Windows account.
2. Choose a table or view, or write one `SELECT` without `ORDER BY`.
3. Press **Load columns**, check the suggested mapping from columns to log fields, and tick **I have checked this mapping**.
   Searches run only after that. Columns without a mapping are kept as fields.

Statements that change data are rejected, and everything runs in a read-only transaction. An index on the time column makes
searches much faster.

A suitable PostgreSQL login:

```text
CREATE ROLE log_reader LOGIN PASSWORD '…';
GRANT USAGE ON SCHEMA public TO log_reader;
GRANT SELECT ON public.app_logs TO log_reader;
```

## Grafana Loki

- **URL**, such as `https://loki.example.com`, with no authentication, a user name and password, or a token.
- **Tenant** only for installations with several tenants.
- **Stream selector** in LogQL, such as `{service_name="orders"}`. **Browse…** lists the labels.

Loki delivers at most 5,000 lines for one single time. A search that meets more ends with an error for this source; narrow it.

## Elasticsearch and OpenSearch

- **Index, data stream or pattern**, such as `logs-*`. Several can be separated by commas.
- **Timestamp field**, usually `@timestamp`.
- **Level field** (a keyword field, such as `log.level`) lets the server filter by level.
- **Point-in-time** keeps pages consistent while new documents arrive. It needs Elasticsearch 7.10 or later.
- An **API key** is supported in addition to user name and token.

## Docker

Reads the containers of the local engine; remote engines are refused. The endpoint of Docker Desktop is
`npipe:////./pipe/docker_engine`. Standard output and standard error can be chosen separately, and lines that belong together
are joined.

## Kubernetes

The easiest way uses the login that `kubectl` already has:

```powershell
kubectl proxy
```

Then use `http://localhost:8001` without authentication. With a token, use an account that may only read pods and their logs.

- **Label selector**, such as `app=orders,tier!=cache`. Pods are looked up at every search, so replaced pods are found.
- **Include the previous run** also shows why a container was restarted.
- Only logs of existing pods can be read. Kubeconfig files and client certificates are not supported.

> This connector was tested against a simulated server only, not yet against a real cluster.

## OpenTelemetry

- **Recorded data:** files that the `file` exporter of the OpenTelemetry Collector writes with `format: json`, with logs and
  traces.
- **Live data:** Log Detective listens on this computer while a live tail is open. Set this in the program that sends:

```powershell
$env:OTEL_EXPORTER_OTLP_ENDPOINT = "http://localhost:4318"
$env:OTEL_EXPORTER_OTLP_PROTOCOL = "http/protobuf"
```

Live data is shown but not stored. gRPC is not supported.

## Windows Event Log

Choose a **channel** such as Application or System, and optionally providers, event IDs, a computer or audit results. The
*Security* channel needs administrator rights or membership in the group *Event Log Readers*.

## Something else?

Export it to a file, or write a connector: see [Extending Log Detective](extending.md).
