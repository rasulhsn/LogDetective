# Investigation platform: roadmap and status

Audience: engineers working on Log Detective. The design is in [architecture.md](architecture.md), the query language in
[ldql.md](ldql.md), plugins in [plugins.md](plugins.md) and measurements in [benchmarks.md](benchmarks.md).

A phase is **done** when its features work in the application and its acceptance criteria are covered by automated tests.
What was not checked, or does less than one might expect, is listed under *Known limitations*.

## Status

| Phase | Content | Status |
|---|---|---|
| 1 | Connector contracts, field access, parser profiles, virtual fields, masking, workspace versions | Done |
| 2 | LDQL: language, engine, editor, visual query builder | Done |
| 3 | Correlation rules, transactions, sequence engine, pattern builder | Done |
| 4 | Waterfall, sequence diagram, service map, timeline, time machine | Done |
| 5 | Checks, reports, new connectors, plugins | Done; Kubernetes was only tested against a simulated server |
| 6 | Large files, integration tests, hardening, documentation | Done, except that Kubernetes has not been run against a real cluster |
| 7 | Clock analysis, remote files over SSH/SFTP, log quality ([release 0.3.0](release-0.3.0.md)) | Done, except that SSH/SFTP has not been run against OpenSSH |

### Checks against real systems

`tests/LogDetective.Integration.Tests` holds one contract that every connector must pass: about 40 searches, small pages,
LDQL, and an unreachable second source.

| Source | Checked against |
|---|---|
| Files | Real files, in the unit tests |
| SQL Server | **Passed** on SQL Server 2025 (LocalDB) |
| Windows Event Log | **Passed** on the `Application` channel of Windows 11 |
| OpenTelemetry | Files and a real HTTP exchange with the built-in receiver; not an SDK or collector of another vendor |
| PostgreSQL 17, Loki 3.3.2, Elasticsearch 8.17, OpenSearch 2.18, Docker Engine 29 | **Passed** in the containers of [tests/environments](../../tests/environments/README.md) on 28 December 2026 |
| SSH/SFTP | **Not run** against OpenSSH. Real SSH connections to a server inside the tests, which also refuses and records every request that would write |
| Kubernetes | **Not run.** Only a simulated server; a pod for the test is described in [kubernetes.yaml](../../tests/environments/kubernetes.yaml) |

The contract found old defects that simulated servers had not shown. All are fixed:
- SQL time filters were shifted by the local UTC offset for columns without a zone.
- Filters on trace, correlation and span ID were declared as supported by four connectors that ignored them.
- Loki, and OpenSearch or Elasticsearch without a point-in-time, stopped without a message when more records shared one
  time than fit in a page. They now read all of them, or report an error at the limit of the server.

## Features and where they live

| Feature | Component | Page |
|---|---|---|
| Correlation rules, transactions, scoring, circular references, clock differences | `Application/Relationships` | Definitions › Correlation rules, Investigate |
| Sequence patterns, versions, live search | `Application/Sequences`, `Application/Definitions` | Patterns |
| LDQL | `Application/Ldql` | Query |
| Waterfall, sequence diagram | `Application/Tracing`, `Application/Visualization` | Investigate |
| Service map and timeline in 2D and 3D, time machine | `Application/Visualization` | Investigate |
| Ten checks, message patterns, own rules | `Application/Detection` | Findings, Definitions |
| Clock analysis, corrected timeline | `Application/Clocks` | Clock Analysis |
| Remote files over SSH/SFTP | `Application/Remote`, `Infrastructure/Sftp` | Sources, Settings |
| Log quality: rules, scores, profiles, snapshots, comparison | `Application/Quality` | Log Quality |
| Parser profiles | `Infrastructure/Files/Parsing/Profiles` | Definitions › Parsers |
| Virtual fields | `Application/Definitions` | Definitions › Virtual fields |
| Search index | `Infrastructure/Files/Indexing` | Sources, Settings |
| Kubernetes, OpenTelemetry, IIS W3C | `Infrastructure/Kubernetes`, `OpenTelemetry`, `Files/Parsing` | Sources |
| Plugins | `Application/Plugins`, `Infrastructure/Plugins` | Settings › Plugins |
| Masking | `Application/Masking` | Settings |
| HTML and PDF reports | `Application/Reporting` | Report |

## Acceptance criteria

| Phase | Criterion | Checked by |
|---|---|---|
| 1 | A regex, JSON or XML format can be added without recompiling and previewed before use | `ParserProfileTests` |
| 1 | A workspace of the previous version opens unchanged; one of a newer version is refused | workspace migration tests |
| 2 | A query gives the same rows whether or not a source filters by itself | `LdqlExecutionTests`, connector contract |
| 2 | Damaged and random query text gives an error with a position, never a crash | grammar tests |
| 2 | A limit that was reached makes the result incomplete, with the reason | `LdqlExecutionTests` |
| 3 | Shared values that are not unique never merge transactions | relationship tests |
| 3 | A missing event is reported as "not observed"; near the end of the data the outcome is open | sequence tests |
| 4 | All views follow one selection and one replay position | `InvestigationPageTests` |
| 4 | The replay shows only recorded events | `VisualizationTests` |
| 5 | Every finding states whether it is observed, statistical or suspected | detector tests |
| 5 | A plugin that was not allowed, or was changed afterwards, runs no code | `PluginTests` |
| 6 | A search with an index gives exactly the records of a search without one, also with a damaged index | `FileIndexTests` |
| 6 | The window handles input while 200,000 records are searched and analysed | `ResponsivenessTests`, see [benchmarks.md](benchmarks.md) |
| 6 | Hostile regular expressions, archives, XML and binary messages end with an error or an incomplete result | orchestrator, parser and connector tests |
| 7 | No offset is claimed when the records do not rule out equal clocks, and no original time is changed | `ClockAnalyzerTests` |
| 7 | An unknown or changed server key ends the connection; no password appears in a message, a log or an export | `ConnectionTests` |
| 7 | Every quality rule finds a log that breaks it and accepts one that does not | `QualityRuleTests` |
| 7 | The same records and profile give the same result, whatever the number of threads is | `QualityAnalyzerTests` |
| 7 | No confidential value reaches a result, a report, a saved result or the clipboard | `QualityResultTests`, `QualityPageTests` |

## Known limitations

**Investigation**
- Investigate, Findings and the service map work on the records loaded in the Log Explorer (200,000 by default). Search first.
- A dependency without span references is *inferred* from the order of records. It is drawn differently and can be hidden.
- Clock differences are estimated and corrected only after the user approves; see [clock analysis](../clock-analysis.md).
- Statistical checks need a sufficiently long recording. They report unusual numbers, not causes.

**Log quality**
- The rules see only what was logged, and rules about messages know English words unless the profile has others.
- Very many different fields, templates or operations are limited; the numbers are then marked as estimated.
- The live analysis keeps no state between two starts, and begins with the last 200 records of each source.

**Files and index**
- Compressed files, JSON arrays and files below 8 MB are not indexed; they are read completely.
- A file that is edited in the middle *and* appended to between two searches is not recognised as changed. Deleting the
  indexes in Settings helps.
- Searches with conditions the index does not know, such as regular expressions, read the whole file.

**Sources**
- SSH/SFTP: no jump hosts, no search index for remote files; checked against a server inside the tests, not yet against OpenSSH.
- Kubernetes: only logs of existing pods; client certificates and kubeconfig files are not read. `kubectl proxy` works.
- OpenTelemetry: data received live is shown but not stored. gRPC is not supported, only OTLP over HTTP.
- Loki delivers at most 5,000 lines, and OpenSearch 10,000 documents, for one single time. A search that meets more ends with
  an error for that source; a narrower search helps.
- HTTP redirects are not followed. The message names the new address, which can be entered instead.

**Reports**
- The PDF writer puts right-to-left and combining scripts in the order of their characters, so Arabic or Hebrew text is
  not shaped correctly. HTML reports are not affected.

**Plugins**
- A plugin has the rights of the user. Allowing one is a decision of trust, not a sandbox. Native libraries are not loaded.

**Workspaces**
- Versions of the application from before the workspace had a schema version open a new workspace without a warning and
  lose the new definitions when they save it. Later versions refuse such a file.
