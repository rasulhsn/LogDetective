# Investigation platform: architecture

Audience: engineers working on Log Detective. Status and limitations are in [roadmap.md](roadmap.md). Section 1 describes the
code before this work and explains why it was changed the way it was.

## 1. Audit of the code before the change

### Strengths to keep
| Area | What exists | Reused by |
|---|---|---|
| Layering | Domain → Application → Infrastructure → Desktop, no back references | everything |
| Connector contract | `ILogSourceConnector`, `ILiveTailConnector`, capability record, generic settings UI | LDQL pushdown, new connectors |
| Orchestration | `QueryOrchestrator`: bounded channel, per-source isolation, timeouts, global limit | LDQL execution reads through it |
| Honest results | `QueryPlan`, `ResultAccuracy`, partial-result reasons | LDQL completeness report |
| Record model | OpenTelemetry-shaped `LogEntry`, never invents a timestamp | all engines |
| Error fingerprinting | `ErrorFingerprinter` | LDQL field `error_pattern` |

### Weaknesses and debt
| Debt | Consequence | Decision |
|---|---|---|
| Parsers are a fixed `switch` in `ParserFactory` | A new format needs a recompile | Data-driven parser profiles |
| Field access is an ordinal `switch` in `WellKnownFields` | No nested paths, aliases or calculated fields | `FieldResolver`, additive; the old API stays |
| `CorrelationEngine` rules are hardcoded | No custom identifiers | Rule engine beside it; the explorer keeps the simple engine |
| `LogQuery` only expresses AND of simple conditions | Cannot express OR, grouping, sequences | LDQL compiles to `LogQuery` as a *pre-filter* and evaluates the rest locally |
| Elasticsearch text search matches whole words | A substring search can miss records | Capability flag; LDQL never pushes text to such a source |
| Workspace document has no schema version | Unsafe to evolve | Versioned document with migrations |
| `LogExplorerViewModel` is large (865 lines) | Hard to extend | New features get their own view models; not rewritten |
| Regexes run with a one second timeout per record | A hostile pattern can still be slow | `SafeRegex`: linear-time engine first, short timeout as fallback |

## 2. Module boundaries

```
Domain          Fields, Parsing, Relationships, Sequences, Detection, Workspaces   immutable definitions, stored in a workspace
Application     Fields/           field names, aliases, nested paths, JSON path, span timing
                Definitions/      the active definitions of the workspace, their validation, import and export
                Ldql/Syntax       lexer, parser, AST, printer                  (no dependency on execution)
                Ldql/Semantics    types, operators, functions, aggregates, binder
                Ldql/Planning     what a source can filter by itself
                Ldql/Execution    streaming operators, limits, completeness
                Ldql/Editing      completion and colours; Ldql/Building: the model of the visual builder
                Relationships/    correlation rules, transactions, scores
                Sequences/        pattern plan and evaluator (used by the builder and by LDQL)
                Tracing/          spans of a transaction, critical path
                Visualization/    sequence diagram, service map, layouts, timeline, replay, camera: data only, no drawing
                Detection/        checks, message patterns
                Reporting/        report model, HTML writer, PDF writer
                Masking/          one masker for display, reports and exports
                Clocks/           offsets between clocks, evidence, corrected timeline
                Quality/          rules, one shared pass, collectors, scoring, profiles, snapshots, comparison, advice
                Remote/           connections, trusted servers, browsing, reading limits, activity: contracts without a protocol
                Plugins/          contracts for plugins
Infrastructure  Files/Parsing     parsers and data-driven profiles
                Files/Reading     bounded line reader with byte positions, decompression limits
                Files/Indexing    search index of large files
                Kubernetes/, OpenTelemetry/, Databases/, Loki/, Elasticsearch/, Docker/, WindowsEventLog/
                Sftp/             the only code that knows SSH: gateway, host key check, remote streams, cache, live tail
                Plugins/          approval and loading
Desktop         one view model per page, no engine logic; Controls/Charts draw the models of Visualization
```

Rules, enforced by `ArchitectureTests`:
- Domain references nothing. Application never references Infrastructure or WPF.
- `Ldql.Syntax` does not reference semantics, planning or execution.
- Relationships and Tracing do not know Detection or Visualization; those do not know Reporting.
- Remote does not know queries or workspaces, and nothing in Sources knows Remote.
- Quality does not know Reporting or Visualization. Detection, Clocks, Relationships, Masking and the other engines do not know Quality.
- View models never use Infrastructure; they receive engines and interfaces through the constructor.

## 3. Decisions

**LDQL is a pipeline.** Clauses run in the order they are written, so `WHERE` before `CORRELATE BY` filters
records and `WHERE` after it filters groups. One rule replaces SQL's `WHERE`/`HAVING` split.

**Hand-written recursive descent parser.** Considered ANTLR (generated code, runtime dependency, weak control over
messages) and parser combinators (extra dependency, hard to recover from errors). The grammar is small and LL(2); an
editor needs precise spans and recovery. Clauses, operators and functions are registered, not hardcoded in the parser.

**Pushdown is only ever a pre-filter.** A connector may return too much, never too little. Every condition is evaluated
again locally, so a query means the same thing on every source.

**One sequence engine.** The visual builder and LDQL's `SEQUENCE` both produce a `SequencePattern`.

**Observation is not proof.** Results use *Confirmed*, *Inferred* and *Unknown*. Time proximity can never be
configured as confirmed. A missing event is reported as "not observed", with the state of the data that was searched.

**Few runtime dependencies.** The editor and the charts are built on WPF, the PDF writer is our own, and OTLP
messages are decoded by a small reader instead of a generated protobuf library. SSH is the exception: cryptography is never written
here. SSH.NET (MIT) was chosen because it is maintained, runs on .NET without native code and offers SFTP with offsets; SshNet.Agent
(MIT) adds SSH agents. Both stay behind `IRemoteGateway`.

**A remote file system without a way to write.** `IRemoteFileSystem` has no function that changes something and none that runs a
command, so no later change can do it by accident. The tests use a server that refuses and records every such request.

**A server is refused first and accepted only by its confirmed key.** The SSH library accepts every host key unless told
otherwise; `SftpGateway` turns that around. No setting and no parameter skips the check.

**Rotation is recognized by content.** SFTP offers no file identity. A follower keeps the text before its position and compares it
after a rotation or a new connection. What cannot be shown to be continuous is reported as a gap or a possible repetition.

**Transactions are never merged by a guess.** Records that share an identifier of one operation form the confirmed core.
Every other shared value only connects cores, with a score. A rule that uses time alone cannot be written.

**3D is a projection, not an engine.** Map and timeline are data; `Camera` projects them, and the same control draws both
views. This avoids a second renderer and keeps selection and colours the same.

**Work happens outside the UI thread.** View models take a snapshot of the records, compute in the background and only
assign the result. `LatestResult` drops a result when the user has changed the settings in the meantime.

**Findings state their basis:** observed, statistical or suspected cause. No check claims a root cause.

**A corrected time is never stored in a record.** Views ask `RecordClock` for the time of a record. A correction therefore cannot be
applied twice, and switching it off needs no undo.

**Quality rules share one pass.** 112 rules that read the logs one after the other would need 112 passes. `QualityPass` examines
batches in parallel and merges their counts in the order of the records, so the result does not depend on the number of threads:

    source → parser → batches → per record: rules and collectors → merge → conclusions of the collectors → scores

- A *record rule* is a function from one record to a verdict. An *aggregate rule* asks a shared collector (fields, services,
  templates, identifiers, operations), so each of these structures exists once.
- Every collector is bounded. What exceeds a bound is counted as "others" or sampled, and the numbers are marked as estimated.
- Scores are calculated from counts afterwards (`QualityScorer`). New weights or limits need no second pass.
- A rule that throws is reported as failed and lowers the coverage; the other rules go on.
- Confidential values are masked when an example is created. Nothing after that point sees the original.

## 4. Reading and the search index

`LineReader` returns lines with their byte positions and a bounded length. A parser that can start in the middle of a file
describes the state it needs (`IRecordParser.Header`), such as the columns of a CSV file.

The index divides a file into blocks of 256 KB. For each block it stores the byte range, line numbers, the smallest and
largest time, the levels and a Bloom filter of 16 KB over pieces of four characters. A search skips the blocks that cannot
contain a match and parses the others as usual, so the index can only make a search faster, never change its result.

- It is written while a file is read, or in advance with a button on the Sources page. Files that grow are extended.
- Every entry has a checksum. A damaged or interrupted index is used up to the last good entry and continued from there.
- It is valid only for the same parser, parser version, encoding and time zone, and for a file whose beginning, indexed end
  and length still match.
- It takes no more space than the limit in Settings; the index that was not used for the longest time is deleted first.
- `LogQuery.Hints` carries conditions that LDQL checks later. A connector may use them to skip records, never to select them.

## 5. Connectors and plugins

A connector declares what it applies at the source (`LogSourceCapabilities`); the planner sends only that and checks
everything again locally. `SupportsIdentifierSearch` covers the search for a trace, span or correlation ID;
`ServerSideFilterFields` lists fields for structured filters, which no built-in connector claims.

Plugins are loaded into their own `AssemblyLoadContext` from the bytes that were hashed, so a file cannot be exchanged
between the check and its use. See [plugins.md](plugins.md).

## 6. Untrusted input

| Input | Protection |
|---|---|
| Regular expressions of users and imported workspaces | `SafeRegex`: linear-time engine, else 250 ms per text; texts that were given up make the result incomplete |
| Archives | At most 20 GB of unpacked data and 10,000 entries |
| XML | DTDs prohibited, no resolver, bounded size |
| OTLP | Bounded message size and nesting; the receiver listens on localhost, only while a live view is open, and refuses requests from web pages |
| Queries | LDQL can only read. SQL conditions are parameters inside a read-only transaction |
| Remote files | The server is refused until its key is confirmed; names and links are data, loops are cut, previews and copies are limited in size |
| Quality profiles | Data only, checked before import; regular expressions run in `SafeRegex` |
| Servers | Credentials are not sent over plain HTTP to another computer; redirects are not followed |
| Reports | HTML has no scripts and a policy that forbids them; every value is encoded |

## 7. Risks

| Risk | Mitigation |
|---|---|
| Grouping, correlation and sorting must hold state | Hard limits on groups and buffered records; hitting one is reported as an incomplete result |
| Hostile regex from an imported workspace | `SafeRegex` |
| Hostile XML | DTDs prohibited, no resolver, bounded size |
| Kubernetes has not been run against a real cluster | One contract for all connectors, ready to run; listed as open in the roadmap |
