<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/logo-banner-dark.svg">
    <img alt="Log Detective" src="docs/assets/logo-banner-light.svg" width="720">
  </picture>
</p>

<p align="center">
  <b>Open, search and investigate logs from anywhere — on your own machine, read-only, fast.</b>
</p>

<p align="center">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white">
  <img alt="Windows 10/11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white">
  <img alt="WPF" src="https://img.shields.io/badge/UI-WPF-1E3A8A">
  <img alt="Local-first" src="https://img.shields.io/badge/data-stays%20local-F59E0B">
  <img alt="Status" src="https://img.shields.io/badge/status-early%20preview-lightgrey">
</p>

<p align="center">
  <img alt="Log Explorer" src="docs/assets/screenshots/log-explorer.png" width="900">
</p>

---

**Log Detective** is a Windows desktop app for people who have to answer the question *"what actually happened?"* from log files. Drop in a folder of rotated, zipped, multi-line logs in any of the common formats and get one searchable, sortable timeline. Errors are grouped automatically, and you can follow a single request across services by its correlation or trace ID.

It runs entirely on your computer. Sources are only ever **read**, nothing is uploaded, and there is no telemetry.

## Contents

- [Features](#features)
- [Getting started](#getting-started)
- [Using Log Detective](#using-log-detective)
- [Supported log formats](#supported-log-formats)
- [Privacy and security](#privacy-and-security)
- [Architecture](#architecture)
- [Roadmap](#roadmap)
- [Contributing](#contributing)

## Features

**Open anything, in one place**
- `.log`, `.txt`, JSON Lines / NDJSON, Serilog CLEF, JSON arrays and CSV. The format is detected automatically, or you can choose it yourself.
- `.gz` and `.zip` archives are read directly, with no extraction step.
- Rotated sets (`app.log`, `app.log.1`, `app.log.2.gz`, `app-2026-12-04.log`) are read in chronological order.
- Multi-line .NET, Java and Python stack traces stay attached to the record they belong to.
- UTF-8, UTF-16 and Windows-1252 are detected automatically.

**Connect to where your logs already are** (always read-only)
- **SQL Server** and **PostgreSQL** log tables or a custom read-only `SELECT`, with a column-mapping wizard, keyset paging and a read-only transaction.
- **Grafana Loki** (stream selector, label discovery, WebSocket live tail) and **Elasticsearch / OpenSearch** (index discovery, point-in-time paging). Log Detective builds the queries for you; there is no box for writing your own LogQL or Query DSL yet.
- **Docker** container logs from the local engine, with stdout/stderr, multi-line joining and live tail.
- **Windows Event Log** channels, filtered by level, event ID, provider, computer and audit result, with live tail.
- Every remote search is re-checked locally, so a search means the same thing for every source. With no time range, remote sources search the last 24 hours instead of scanning everything.

**Search that keeps up**
- Plain-text or regex search across message, exception and fields, with optional case sensitivity.
- Filters for level (Trace → Critical, plus *Unknown*), time range and *errors only* / *malformed only*.
- A dedicated box for a Correlation ID, Trace ID or Span ID.
- Multiple sources are searched in parallel and the results stream in. Every search can be cancelled and has a result limit, so the UI never freezes.
- The app is honest about results. Every source shows whether its search finished, failed, timed out or hit the limit. Filters a source cannot apply are never silently dropped.

**Investigate**
- **Live tail** follows a file as it is written. It detects rotation and truncation, and pausing never loses lines.
- **Error Analysis** groups errors by a deterministic fingerprint: exception type plus the message and stack trace with variable values removed. Each group shows counts, first/last seen, trend and related identifiers. Known errors can be ignored and important ones bookmarked.
- **Correlation Explorer** shows every record that shares an identifier, across all selected sources, as one timeline. Matches are labelled *exact* or *heuristic*, and records without a timestamp are listed separately. No times are ever invented.
- A **record detail** panel has normalized fields, the original raw text, a JSON tree and the parsed exception.
- **Analytics** shows volume over time, levels, top services, hosts and errors for the current results, always labelled *exact* or *partial*.
- **Compare** puts two sources side by side: levels, coverage in UTC, and error groups found only in A, only in B, or in both.
- **Investigation notes** keep findings and next steps with the workspace.

**Keep your work**
- **Workspaces** group sources, saved queries, bookmarks and ignored errors.
- Query history and recent files are kept.
- Workspaces can be exported to JSON and imported again. Exports never include credentials.
- Results can be exported to **CSV, JSON, JSON Lines or TXT**. CSV export is protected against formula injection, and you are warned first if the records look like they contain secrets.
- Dark and light themes.

<table>
  <tr>
    <td><img alt="Error Analysis" src="docs/assets/screenshots/error-analysis.png"></td>
    <td><img alt="Correlation Explorer" src="docs/assets/screenshots/correlation.png"></td>
  </tr>
  <tr>
    <td align="center"><sub>Error Analysis: deterministic grouping, trend and related IDs</sub></td>
    <td align="center"><sub>Correlation Explorer: one request across all sources</sub></td>
  </tr>
</table>

## Getting started

### Requirements

- Windows 10 or Windows 11, x64
- The [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) to build from source

> There are no pre-built releases yet. Building takes about a minute.

### Build and run

```powershell
git clone https://github.com/rasulhsn/LogDetective.git
cd LogDetective
dotnet run --project src/LogDetective.Desktop
```

You can pass files or folders on the command line to open them straight away:

```powershell
dotnet run --project src/LogDetective.Desktop -- C:\logs\orders-api.log C:\logs\payments\
```

### Make a standalone executable

Build a self-contained, single-file `LogDetective.exe` that runs on machines without .NET installed:

```powershell
dotnet publish src/LogDetective.Desktop -c Release -r win-x64 --self-contained `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

Then run `publish\LogDetective.exe`.

### Run the tests

```powershell
dotnet test LogDetective.sln
```

## Using Log Detective

### 1. Open logs
Use **Ctrl+O** (files), **Ctrl+Shift+O** (folder), or drag files, folders and archives onto the window. Each one becomes a *source* in the current workspace. Use the checkboxes in the left sidebar to choose which sources a search covers.

To change how a source is read, open the **Sources** page (Ctrl+4). There you can:
- set the parser, encoding and time zone used for timestamps that have none;
- set a custom *record start pattern* for unusual multi-line formats;
- include or exclude rotated files;
- press **Test** to see what was detected.

To connect to a database, Loki, Elasticsearch, Docker or the Windows Event Log, use **+ Add source** on the same page. Fill in the connection, use **Browse…** to pick tables, indices, labels, containers or channels from the server, then **Test connection** and **Save**. For databases, press **Load columns**, check the suggested mapping and confirm it. Use an account with read-only permissions: Log Detective never writes, but that is the real protection.

### 2. Search
Type in the search box and press **Enter** or **F5**.

| Control | What it does |
|---|---|
| `.*` | Treat the search text as a regular expression |
| `Aa` | Make the search case-sensitive |
| Level chips | Show or hide Trace, Debug, Info, Warning, Error, Critical and Unknown |
| Identifier box | Match a Correlation ID, Trace ID or Span ID exactly |
| Time range | All time, the last 5 m / 15 m / 1 h / 24 h / 7 d, or a custom range |
| Errors only / Malformed | Quick filters for error records and lines that could not be parsed |

To sort, click a column header. To show or hide columns, right-click a header. To filter by a record's identifier, find related records, bookmark it, or copy its message, raw text or JSON, right-click the record.

### 3. Investigate
- **Error Analysis** (Ctrl+2) groups the errors in the current results. Select a group to see its records, trend and related IDs. Click an ID to trace it.
- **Correlation** (Ctrl+3) takes an identifier and builds a cross-source timeline.
- **Analytics** (Ctrl+5) and **Compare** (Ctrl+6) summarise the current results; **Notes** (Ctrl+7) keeps your findings.
- **Live tail** follows the selected file sources in real time. Use *Pause* to read without losing lines.
- **Save query…** keeps the current search in the workspace. Saved queries and recent queries appear in the sidebar.

### Keyboard shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+O` / `Ctrl+Shift+O` | Open files / open a folder |
| `Enter` / `F5` | Run search |
| `Esc` | Cancel the running search |
| `Ctrl+E` | Export results |
| `Ctrl+1` … `Ctrl+7` | Log Explorer, Error Analysis, Correlation, Sources, Analytics, Compare, Notes |

## Supported log formats

| Format | Notes |
|---|---|
| Plain text (`.log`, `.txt`) | Common layouts: `2026-12-04 10:00:00.123 [ERR] …`, `ERROR …` lines, Microsoft console output (`fail: Category[0]`), time-only headers, `key=value` pairs. Multi-line records are joined. |
| JSON Lines / NDJSON | Serilog CLEF (`@t`, `@l`, `@m`, `@x`), Elastic ECS (`@timestamp`, `log.level`, `error.*`), OpenTelemetry-style fields, and common aliases (`level`, `msg`, `trace_id`, `CorrelationId`, …) |
| JSON array | Streamed, so large files do not have to fit in memory |
| CSV | Header row required. Columns are mapped to timestamp, level, message and so on by name. |
| `.gz`, `.zip` | Read directly. A `.zip` can contain several log files. |

Timestamps keep their original offset and are compared in UTC. A timestamp without a zone is read as local time or UTC, depending on your setting. Records with no timestamp keep their position in the file and are never given a made-up time.

## Privacy and security

- **Local-first.** Your logs stay on your computer, and Log Detective never sends them anywhere.
- **Read-only.** Files are opened with shared read access. Databases are queried with parameterized `SELECT`s inside a read-only transaction, custom queries that could modify data are rejected, and only the read-only parts of the Docker and HTTP APIs are used. Nothing is ever written to, renamed or deleted in a source.
- **No telemetry.** There is nothing to opt out of.
- **Secrets** (database passwords, API keys, tokens) are stored with Windows DPAPI (current-user scope). They are never written to workspace exports or diagnostic logs, and credentials are never sent over plain HTTP to another computer.
- **Diagnostic logs** contain application events only, never log payloads.

| What | Where |
|---|---|
| Workspaces, settings, history | `%LOCALAPPDATA%\LogDetective\logdetective.db` (SQLite) |
| Diagnostic logs | `%LOCALAPPDATA%\LogDetective\logs\` |

## Architecture

Log Detective is a layered modular monolith. Each kind of log source is a *connector* that plugs into a shared contract.

```
src/
  LogDetective.Domain          Normalized LogEntry, severities, queries, error fingerprinting, workspaces (no dependencies)
  LogDetective.Application     Connector contracts, query planner, multi-source orchestrator, correlation,
                               error grouping, analytics and source comparison, export, workspace services
  LogDetective.Infrastructure  Connectors: files (encodings, archives, rotation, parsers, tail), SQL Server, PostgreSQL,
                               Loki, Elasticsearch/OpenSearch, Docker, Windows Event Log; SQLite storage, DPAPI
  LogDetective.Desktop         WPF + MVVM user interface
tests/                         xUnit test projects for each layer
```

To add a new source type:
1. Implement `ILogSourceConnector`, and `ILiveTailConnector` if the source supports streaming.
2. Declare its capabilities (which filters it can run on the server, sorting, tail support and so on).
3. Register it in dependency injection.

The query planner reads the declared capabilities. It sends what the source supports to the server and runs the rest locally, so a search behaves the same against every source.

**Tech stack:** C# / .NET 10 · WPF · CommunityToolkit.Mvvm · SQLite + Dapper · Serilog · Microsoft.Extensions.DependencyInjection · xUnit + NSubstitute.

## Roadmap

- [x] Local files: parsers, archives, rotation, multi-line, encodings
- [x] Search, filters, live tail, error grouping, correlation, export, workspaces
- [x] SQL Server and PostgreSQL log tables
- [x] Grafana Loki and Elasticsearch / OpenSearch
- [x] Docker container logs and Windows Event Log
- [x] Analytics, source comparison and investigation notes
- [ ] Local full-text index for very large files
- [ ] XML logs, HTML investigation reports and time-range comparison
- [ ] Optional AI assistance (off by default, explicit opt-in)

## Contributing

Issues and pull requests are welcome. Before opening a PR, run `dotnet build` and `dotnet test`. The build must have no warnings and all tests must pass. For a new connector or parser, please include tests that use small sample files.

The logo is in [`docs/assets`](docs/assets/): `logo.svg`, `logo.png` (512 px) and `logo.ico`, plus banner versions for light and dark backgrounds.
