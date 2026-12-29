# Changelog

## Unreleased

## 0.3.0 (29 December 2026)

### Added
- **Clock Analysis** (`Ctrl+L`): offsets, drift, sudden changes and time zones between services, with ranges and evidence levels, and a corrected timeline that never changes the records
- LDQL field `corrected_timestamp`
- **Remote files over SSH/SFTP**: a wizard with host key verification, a file explorer with preview, reading only the end of large files, and a live tail that survives rotation and lost connections and marks what it cannot prove. Passwords, private keys and SSH agents
- **Log Quality** (`Ctrl+Q`): 112 rules judge how useful, complete and safe the logs are. A score with a documented formula, ten profiles and your own, a schema explorer, volume and cost, advice with code examples, saved results and comparisons, reports as PDF, HTML, JSON and CSV
- Plugins can add quality rules
- Text logs in the default layouts of Logback, log4j, Spring Boot and .NET: thread, logger and event ID become fields
- Masking also knows session IDs, cookies, authorization headers, secrets in URLs, phone numbers and personal identifiers

### Changed
- A result that was read only in part is marked as partial on every page that uses it

### Fixed
- One record could still appear after a live tail was paused

## 0.2.0 (28 December 2026)

### Added
- **LDQL**, a read-only query language for all sources, with an editor, a visual builder and an execution plan
- **Investigate**: waterfall, sequence diagram, service map, event timeline in 2D and 3D, and a time machine
- **Patterns** that find incomplete, late, repeated or wrongly ordered processes, also live
- **Findings**: ten checks with adjustable limits, and your own rules
- **Reports** as PDF and HTML
- **Definitions**: parser profiles, virtual fields, correlation rules and detection rules, with import and export
- Sources: Kubernetes, OpenTelemetry and IIS W3C logs
- Plugins for sources, formats and checks
- Search index for large files
- Masking of sensitive values
- Quick access (`Ctrl+K`), hiding the side panel (`Ctrl+B`), switching the theme (`Ctrl+T`)
- A setup and a portable version for Windows
- Complete documentation and a website

### Changed
- New design with grouped navigation, smooth scrolling and transitions. Pages keep their state
- Records of several sources are put into one order of time when a search has finished

### Fixed
- Records that had already been read were lost when a source ended through a limit, a timeout, an error or cancellation
- SQL time filters were shifted by the local UTC offset for columns without a time zone
- Searches for a trace, span or correlation ID were ignored by four connectors
- Loki, and Elasticsearch or OpenSearch without a point-in-time, could leave out records that share one time

## 0.1.0

First version: files, SQL Server, PostgreSQL, Loki, Elasticsearch and OpenSearch, Docker, Windows Event Log; search, live tail, error
analysis, correlation, analytics, comparison, notes, workspaces and export.
