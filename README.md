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
  <a href="https://rasulhsn.github.io/LogDetective/"><b>Website</b></a> ·
  <a href="https://github.com/rasulhsn/LogDetective/releases/latest"><b>Download</b></a> ·
  <a href="docs/getting-started.md">Getting started</a> ·
  <a href="docs/user-guide.md">User guide</a> ·
  <a href="docs/ldql-cookbook.md">Query cookbook</a> ·
  <a href="docs/extending.md">Extend it</a> ·
  <a href="docs/troubleshooting.md">Help</a>
</p>

<p align="center">
  <img alt="Log Explorer" src="docs/assets/screenshots/log-explorer.png" width="900">
</p>

---

**Log Detective** is a Windows desktop app for people who have to answer the question *"what actually happened?"* from log files. Drop in a folder of rotated, zipped, multi-line logs in any of the common formats and get one searchable, sortable timeline. Errors are grouped automatically, and you can follow a single request across services by its correlation or trace ID.

It runs entirely on your computer. Sources are only ever **read**, nothing is uploaded, and there is no telemetry. Every result is computed by fixed rules: there is no AI, and guesses are always labelled as guesses.

## Contents

- [Features](#features)
- [Getting started](#getting-started)
- [Using Log Detective](#using-log-detective)
- [Supported log formats](#supported-log-formats)
- [Privacy and security](#privacy-and-security)
- [Documentation](#documentation)
- [Architecture](#architecture)
- [Roadmap](#roadmap)
- [Contributing](#contributing)

## Features

**Open anything, in one place**
- `.log`, `.txt`, JSON Lines / NDJSON, Serilog CLEF, JSON arrays, CSV and IIS W3C logs. The format is detected automatically, or you can choose it yourself.
- For any other text, JSON or XML format, describe it once as a **parser profile** and check it in a preview. No code needed.
- An optional **search index** finds one trace in a 100 MB file in about 20 ms instead of 2.5 s.
- `.gz` and `.zip` archives are read directly, with no extraction step.
- Rotated sets (`app.log`, `app.log.1`, `app.log.2.gz`, `app-2026-12-04.log`) are read in chronological order.
- Multi-line .NET, Java and Python stack traces stay attached to the record they belong to.
- UTF-8, UTF-16 and Windows-1252 are detected automatically.

**Connect to where your logs already are** (always read-only)
- **SQL Server** and **PostgreSQL** log tables or a custom read-only `SELECT`, with a column-mapping wizard, keyset paging and a read-only transaction.
- **Grafana Loki** (stream selector, label discovery, WebSocket live tail) and **Elasticsearch / OpenSearch** (index discovery, point-in-time paging). Log Detective builds the queries for you.
- **Docker** container logs from the local engine, with stdout/stderr, multi-line joining and live tail.
- **Kubernetes** pod logs and **OpenTelemetry** logs and traces, from OTLP files or live from programs on your computer.
- **Files on a server over SSH/SFTP**, with a password, a private key or an SSH agent. Only the needed part of a large file is transferred, and a live tail survives rotation and lost connections. An unknown or changed server key always stops the connection.
- **Windows Event Log** channels, filtered by level, event ID, provider, computer and audit result, with live tail.
- Every remote search is re-checked locally, so a search means the same thing for every source. With no time range, remote sources search the last 24 hours instead of scanning everything.
- **Plugins** can add sources, formats and checks. None runs before you have allowed it.

**Search that keeps up**
- Plain-text or regex search across message, exception and fields, with optional case sensitivity.
- Filters for level (Trace → Critical, plus *Unknown*), time range and *errors only* / *malformed only*.
- A dedicated box for a Correlation ID, Trace ID or Span ID.
- Multiple sources are searched in parallel and the results stream in. Every search can be cancelled and has a result limit, so the UI never freezes.
- The app is honest about results. Every source shows whether its search finished, failed, timed out or hit the limit. Filters a source cannot apply are never silently dropped.

**Reconstruct what happened**
- **Investigate** joins records of all sources into transactions and shows them as a trace waterfall, a sequence diagram, a service map and an event timeline, the last two also in 3D. The time machine replays the recorded events. All views share one selection.
- **Patterns** describe how a process should run, for example *received → paid → shipped within 10 seconds*. Log Detective lists the runs that are incomplete, late, out of order or repeated, also live.
- **Correlation rules** relate records that have no common trace ID. Such relationships are marked *inferred* and never mixed with *confirmed* ones.
- **Findings** runs ten checks: bottlenecks, retry storms, duplicates, error bursts, failure propagation, new errors, differences between versions, gaps, unusual volume and rare messages. Your own checks are simple queries.
- **LDQL** is a read-only query language that works the same on every source, with completion, a visual builder and an execution plan. See the [language reference](docs/platform/ldql.md).
- **Reports** collect the evidence as PDF or HTML and always say what was incomplete.

```sql
FROM all_sources
LAST 24h
WHERE level >= "Error"
GROUP BY service, error_pattern AGGREGATE max(timestamp) AS latest
ORDER BY count DESC
```

**Trust the order, and improve the logs**
- **Clock Analysis** estimates how far the clocks of your services are apart, with a range and the strength of the evidence, and can correct the timeline. The records keep their original times. See [how it works](docs/clock-analysis.md).
- **Log Quality** judges the logs themselves with 112 rules: missing identifiers, errors without a stack trace, secrets in clear text, noise, and what you would miss in an investigation. The [formula](docs/log-quality.md#how-the-score-is-calculated) is documented, and every lost point leads to the records behind it.
- Ten **quality profiles** for APIs, microservices, workers, event-driven and legacy systems, and your own. Save results and **compare** them before and after a change.

**Look closer**
- **Live tail** follows a file as it is written. It detects rotation and truncation, and pausing never loses lines.
- **Error Analysis** groups errors by a deterministic fingerprint: exception type plus the message and stack trace with variable values removed. Each group shows counts, first/last seen, trend and related identifiers. Known errors can be ignored and important ones bookmarked.
- **Correlation Explorer** shows every record that shares an identifier, across all selected sources, as one timeline. Matches are labelled *exact* or *heuristic*, and records without a timestamp are listed separately. No times are ever invented.
- A **record detail** panel has normalized fields, the original raw text, a JSON tree and the parsed exception.
- **Analytics** shows volume over time, levels, top services, hosts and errors for the current results, always labelled *exact* or *partial*.
- **Compare** puts two sources side by side: levels, coverage in UTC, and error groups found only in A, only in B, or in both.
- **Investigation notes** keep findings and next steps with the workspace.

**Keep your work**
- **Workspaces** group sources, saved queries, bookmarks and ignored errors, and keep your rules, patterns, parsers, virtual fields and layouts.
- Query history and recent files are kept.
- Workspaces can be exported to JSON and imported again. Exports never include credentials.
- Results can be exported to **CSV, JSON, JSON Lines or TXT**. CSV export is protected against formula injection, and you are warned first if the records look like they contain secrets.
- Dark and light themes, and quick access (**Ctrl+K**) to every page and command.

<table>
  <tr>
    <td><img alt="Trace waterfall" src="docs/assets/screenshots/investigate.png"></td>
    <td><img alt="LDQL query" src="docs/assets/screenshots/ldql.png"></td>
  </tr>
  <tr>
    <td align="center"><sub>Investigate: the waterfall of a failed order</sub></td>
    <td align="center"><sub>LDQL: orders that were never shipped, as far as the logs show</sub></td>
  </tr>
  <tr>
    <td><img alt="Service map" src="docs/assets/screenshots/service-map.png"></td>
    <td><img alt="Event timeline in 3D" src="docs/assets/screenshots/timeline-3d.png"></td>
  </tr>
  <tr>
    <td align="center"><sub>Service map: dependencies found in the logs</sub></td>
    <td align="center"><sub>Timeline: records and errors per service</sub></td>
  </tr>
  <tr>
    <td><img alt="Findings" src="docs/assets/screenshots/findings.png"></td>
    <td><img alt="Patterns" src="docs/assets/screenshots/patterns.png"></td>
  </tr>
  <tr>
    <td align="center"><sub>Findings: what is unusual, with the evidence</sub></td>
    <td align="center"><sub>Patterns: processes that did not run as they should</sub></td>
  </tr>
  <tr>
    <td><img alt="Error Analysis" src="docs/assets/screenshots/error-analysis.png"></td>
    <td><img alt="Correlation Explorer" src="docs/assets/screenshots/correlation.png"></td>
  </tr>
  <tr>
    <td align="center"><sub>Error Analysis: deterministic grouping, trend and related IDs</sub></td>
    <td align="center"><sub>Correlation Explorer: one request across all sources</sub></td>
  </tr>
  <tr>
    <td><img alt="Log Quality" src="docs/assets/screenshots/log-quality.png"></td>
    <td><img alt="Clock Analysis" src="docs/assets/screenshots/clock-analysis.png"></td>
  </tr>
  <tr>
    <td align="center"><sub>Log Quality: how good the logs are, and what to improve first</sub></td>
    <td align="center"><sub>Clock Analysis: which clock is wrong, and how sure that is</sub></td>
  </tr>
</table>

## Getting started

### Download

For Windows 10 and 11, x64. Nothing else has to be installed. There is no version for Linux or macOS yet.

| File | Use it when |
|---|---|
| [LogDetective-Setup.exe](https://github.com/rasulhsn/LogDetective/releases/latest/download/LogDetective-Setup.exe) | you want to install it. It needs no administrator rights and updates an older version |
| [LogDetective-Portable.exe](https://github.com/rasulhsn/LogDetective/releases/latest/download/LogDetective-Portable.exe) | you want one file that runs without being installed |

The files are not signed yet, so Windows may warn about an unknown publisher. `SHA256SUMS.txt` on the [release page](https://github.com/rasulhsn/LogDetective/releases/latest) has their checksums.

### Build and run

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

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

Then run `publish\LogDetective.exe`. To build the setup as well, see [CONTRIBUTING.md](CONTRIBUTING.md#make-a-release).

### Run the tests

```powershell
dotnet test LogDetective.sln
```

Tests against real servers are skipped unless you name the servers; see [tests/environments](tests/environments/README.md). How fast the application is, and how to measure it, is described in [benchmarks.md](docs/platform/benchmarks.md).

## Using Log Detective

### 1. Open logs
Use **Ctrl+O** (files), **Ctrl+Shift+O** (folder), or drag files, folders and archives onto the window. Each one becomes a *source* in the current workspace. Use the checkboxes in the left sidebar to choose which sources a search covers.

To change how a source is read, open the **Sources** page (Ctrl+4). There you can:
- set the parser, encoding and time zone used for timestamps that have none;
- set a custom *record start pattern* for unusual multi-line formats;
- include or exclude rotated files;
- press **Test** to see what was detected.

For log files on a server, choose **Add remote files…**. A wizard asks for the connection, shows the fingerprint of the server for you to check, and lets you tick files in an explorer with a preview. See [remote files](docs/remote-files.md).

To connect to a database, Loki, Elasticsearch, Docker, Kubernetes, OpenTelemetry or the Windows Event Log, use **+ Add source** on the same page. Fill in the connection, use **Browse…** to pick tables, indices, labels, containers or channels from the server, then **Test connection** and **Save**. For databases, press **Load columns**, check the suggested mapping and confirm it. Use an account with read-only permissions: Log Detective never writes, but that is the real protection.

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
The pages for analysis work on the records that your last search loaded.

- **Investigate** (Ctrl+I) shows the transactions. Select one on the left, then switch between the views. Press *Play* to replay the events.
- **Findings** (Ctrl+J) lists what the checks found, with the records behind it. Tick a finding to put it in the report.
- **Clock Analysis** (Ctrl+L) compares the clocks of the services.
- **Log Quality** (Ctrl+Q) judges the logs themselves. It can also read the ticked sources directly.
- **Error Analysis** (Ctrl+2) groups the errors. Select a group to see its records, trend and related IDs. Click an ID to trace it.
- **Report** (Ctrl+R) writes the PDF or HTML file.

The [user guide](docs/user-guide.md) explains every page.

### Keyboard shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+K` | Quick access to pages and commands |
| `Ctrl+O` / `Ctrl+Shift+O` | Open files / open a folder |
| `F5` / `Esc` | Run what the current page does / cancel |
| `Ctrl+E` | Export results |
| `Ctrl+B` / `Ctrl+T` | Side panel / dark or light theme |

All others are in the [user guide](docs/user-guide.md#keyboard-shortcuts).

## Supported log formats

| Format | Notes |
|---|---|
| Plain text (`.log`, `.txt`) | Common layouts: `2026-12-04 10:00:00.123 [ERR] …`, `ERROR …` lines, Microsoft console output (`fail: Category[0]`), time-only headers, `key=value` pairs. Multi-line records are joined. |
| JSON Lines / NDJSON | Serilog CLEF (`@t`, `@l`, `@m`, `@x`), Elastic ECS (`@timestamp`, `log.level`, `error.*`), OpenTelemetry-style fields, and common aliases (`level`, `msg`, `trace_id`, `CorrelationId`, …) |
| JSON array | Streamed, so large files do not have to fit in memory |
| CSV | Header row required. Columns are mapped to timestamp, level, message and so on by name. |
| IIS W3C | The columns are read from the `#Fields` lines, also when they change within a file. |
| OTLP JSON | Log and trace exports of OpenTelemetry collectors |
| Your own | Text by regular expression, JSON by path or XML by element, with your own date formats and level names |
| `.gz`, `.zip` | Read directly. A `.zip` can contain several log files. |

Timestamps keep their original offset and are compared in UTC. A timestamp without a zone is read as local time or UTC, depending on your setting. Records with no timestamp keep their position in the file and are never given a made-up time.

## Privacy and security

- **Local-first.** Your logs stay on your computer, and Log Detective never sends them anywhere.
- **Read-only.** Files are opened with shared read access. Remote files are read over SFTP only. Databases are queried with parameterized `SELECT`s inside a read-only transaction, custom queries that could modify data are rejected, and only the read-only parts of the Docker and HTTP APIs are used. Nothing is ever written to, renamed or deleted in a source.
- **No telemetry.** There is nothing to opt out of.
- **Secrets** (database passwords, API keys, tokens) are stored with Windows DPAPI (current-user scope). They are never written to workspace exports or diagnostic logs, and credentials are never sent over plain HTTP to another computer.
- **Masking** hides passwords, tokens, keys, sessions, e-mail addresses, card and phone numbers and your own patterns. It is on by default for reports and always on in Log Quality; switch it on in Settings to apply it everywhere.
- **SSH keys of servers** are confirmed by you. No command is run on a server and nothing is written there.
- **Plugins** run with your rights. Allow only those you trust; a plugin whose files change must be allowed again.
- **Diagnostic logs** contain application events only, never log payloads.

| What | Where |
|---|---|
| Workspaces, settings, history | `%LOCALAPPDATA%\LogDetective\logdetective.db` (SQLite) |
| Diagnostic logs | `%LOCALAPPDATA%\LogDetective\logs\` |
| Search indexes of large files | `%LOCALAPPDATA%\LogDetective\index\` (limited to 1 GB, can be deleted in Settings) |
| Copies of remote files, only if switched on for a source | `%LOCALAPPDATA%\LogDetective\remote-cache\` (up to 512 MB) |
| Plugins | `%LOCALAPPDATA%\LogDetective\plugins\` |

Details are in [privacy and security](docs/privacy-and-security.md).

## Documentation

| | |
|---|---|
| [Getting started](docs/getting-started.md) | From the download to the first answer |
| [User guide](docs/user-guide.md) | Every page and all shortcuts |
| [Sources](docs/sources.md) | How to connect each kind of source |
| [Remote files](docs/remote-files.md) | Logs on a server over SSH/SFTP |
| [Clock analysis](docs/clock-analysis.md) | How offsets are estimated and corrected |
| [Log quality](docs/log-quality.md) and [rule catalog](docs/quality-rules.md) | The score, profiles and all rules |
| [Log formats](docs/formats.md) | What is recognised, and how to describe your own format |
| [LDQL cookbook](docs/ldql-cookbook.md) and [reference](docs/platform/ldql.md) | The query language |
| [Extending](docs/extending.md) | Definitions, plugins and connectors |
| [Troubleshooting](docs/troubleshooting.md) | Common problems and questions |
| [Changelog](CHANGELOG.md) | What is new |

## Architecture

Log Detective is a layered modular monolith. Each kind of log source is a *connector* that plugs into a shared contract.

```
src/
  LogDetective.Domain          Normalized LogEntry, severities, queries, error fingerprinting, workspaces (no dependencies)
  LogDetective.Application     Connector contracts, query planner and orchestrator, LDQL, relationships, sequence patterns,
                               checks, clock analysis, log quality, visualization models, reports, masking, workspace services
  LogDetective.Infrastructure  Connectors: files (encodings, archives, rotation, parsers, tail), SSH/SFTP, SQL Server, PostgreSQL,
                               Loki, Elasticsearch/OpenSearch, Docker, Kubernetes, OpenTelemetry,
                               Windows Event Log; search index, plugins, SQLite storage, DPAPI
  LogDetective.Desktop         WPF + MVVM user interface
tests/                         xUnit test projects for each layer, and a contract for connectors against real servers
benchmarks/                    Reproducible measurements
samples/                       A sample plugin
```

The design is described in [architecture.md](docs/platform/architecture.md). To add a new source type, write a plugin, or extend the application (both are explained in [Extending](docs/extending.md)):
1. Implement `ILogSourceConnector`, and `ILiveTailConnector` if the source supports streaming.
2. Declare its capabilities (which filters it can run on the server, sorting, tail support and so on).
3. Register it in dependency injection.

The query planner reads the declared capabilities. It sends what the source supports to the server and runs the rest locally, so a search behaves the same against every source.

**Tech stack:** C# / .NET 10 · WPF · CommunityToolkit.Mvvm · SQLite + Dapper · Serilog · SSH.NET · Microsoft.Extensions.DependencyInjection · xUnit + NSubstitute.

## Roadmap

- [x] Local files: parsers, archives, rotation, multi-line, encodings
- [x] Search, filters, live tail, error grouping, correlation, export, workspaces
- [x] SQL Server and PostgreSQL log tables
- [x] Grafana Loki and Elasticsearch / OpenSearch
- [x] Docker container logs and Windows Event Log
- [x] Analytics, source comparison and investigation notes
- [x] Search index for large files, XML logs and parser profiles
- [x] LDQL, patterns, correlation rules, visual investigation, findings and reports
- [x] Kubernetes, OpenTelemetry and plugins
- [x] Checks against real SQL Server, PostgreSQL, Loki, Elasticsearch, OpenSearch and Docker
- [x] Remote files over SSH/SFTP, clock analysis and log quality
- [ ] Checks against a real Kubernetes cluster and an OpenSSH server

Details and known limitations are in the [platform roadmap](docs/platform/roadmap.md).

## Contributing

Issues and pull requests are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) explains how to build, test and structure a change. Please report security problems [privately](SECURITY.md).

The logo is in [`docs/assets`](docs/assets/): `logo.svg`, `logo.png` (512 px) and `logo.ico`, plus banner versions for light and dark backgrounds.

## License

[MIT](LICENSE) © Rasul Huseynov
