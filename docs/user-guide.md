# User guide

- [The window](#the-window)
- [Log Explorer](#log-explorer)
- [Query](#query)
- [Patterns](#patterns)
- [Investigate](#investigate)
- [Clock Analysis](#clock-analysis)
- [Findings](#findings)
- [Log Quality](#log-quality)
- [Error Analysis](#error-analysis)
- [Correlation](#correlation)
- [Analytics and Compare](#analytics-and-compare)
- [Notes and Report](#notes-and-report)
- [Definitions](#definitions)
- [Settings](#settings)
- [Workspaces](#workspaces)
- [Keyboard shortcuts](#keyboard-shortcuts)

## The window

![Quick access](assets/screenshots/quick-access.png)

- The **navigation** on the left groups the pages by task: search, analyze, document, set up. The button in the upper left
  corner reduces it to icons.
- The **side panel** holds the sources of the workspace with a check box each, saved and recent queries, bookmarks and recent
  files. **Ctrl+B** hides it.
- **Quick access** (**Ctrl+K**) finds pages and commands by a few letters: `err ana` is enough for Error Analysis.
- A page keeps its position, selection and column widths when you go to another one and come back.
- **Ctrl+T** switches between the dark and the light theme.

A search covers only the ticked sources. LDQL queries over `all_sources` and patterns cover every *enabled* source; a source
is enabled or disabled on the Sources page. Log files on a server are added there with **Add remote files…**; see
[Remote files over SSH/SFTP](remote-files.md).

## Log Explorer

![Log Explorer](assets/screenshots/log-explorer.png)

| Control | What it does |
|---|---|
| Search box | Finds text in the message, the exception and the fields |
| `.*` | Reads the text as a regular expression |
| `Aa` | Distinguishes upper and lower case |
| Identifier box | Exact match on trace, span and correlation ID |
| Time range | All time, the last 5 m / 15 m / 1 h / 24 h / 7 d, or your own range |
| Level chips | Show or hide a level. *Unknown* stands for records without a recognisable level |
| Errors only | Shortcut for *Error* and *Critical* |
| Malformed | Only records that could not be parsed completely |

- Records of several sources are put into one order of time when the search has finished. Click a header to sort by a column.
- Right-click a header to choose the columns. Drag headers to change their order.
- The line above the table tells you for each source whether it finished, failed, timed out or reached the limit, and which
  part of the search it did itself. A failing source never stops the others.
- Remote sources search the last 24 hours when you give no time range.

**Right-click a record** to filter by its identifier, find related records, bookmark it, export the selection, or copy the
message, the original text or the JSON.

**Live tail** follows the ticked sources that support it: files, Loki, Docker, Kubernetes, OpenTelemetry and the Windows
Event Log. While it is paused, new lines are kept, not lost.

**Export** writes CSV, JSON, JSON Lines or text. You are warned first when the records seem to contain secrets.

**Log quality** passes the shown or the selected records on to the [quality analysis](#log-quality).

## Query

![LDQL](assets/screenshots/ldql.png)

LDQL is a read-only query language that means the same on every source. The editor completes fields, functions and keywords,
and underlines mistakes with a reason. **Ctrl+Enter** runs the query, **Ctrl+Shift+F** formats it, **Ctrl+S** saves it.

- **Visual builder** shows the same query as a form. Text and form always stay the same.
- **Plan** shows which conditions run at the source and which on your computer.
- **Notes** says what was left out or is incomplete.
- **Open in Log Explorer** hands the records of a result to all other pages.

![Visual builder](assets/screenshots/query-builder.png)

Start with **Templates**, the [cookbook](ldql-cookbook.md) or the [reference](platform/ldql.md).

## Patterns

![Patterns](assets/screenshots/patterns.png)

A pattern describes how a process should run: which events belong to it, in which order, and how long it may take.

1. Choose **New** or a template: request and response, order process, success or failure, message queue, repeated failures.
2. **Same** names the field that all events of one process share, usually `correlation_id`.
3. For every event, give the condition, whether it is required, optional or forbidden, how often it may occur, and the time
   since the previous event.
4. Press **Search all sources**.

| Result | Meaning |
|---|---|
| Complete | All required events were seen, in order and in time |
| Incomplete | A required event was not observed |
| Undecided | The data ends before the time limit, so the event may still follow |
| Late, wrong order, repeated | The events were seen, but not as described |

"Not observed" means that the event is not in the searched logs. The operation may still have happened.

**Clock tolerance** accepts events that are slightly out of order because the clocks of two servers differ.
**Follow live tail** checks the pattern again whenever new records arrive. Each saved change creates a version that you can
go back to.

## Investigate

![Waterfall](assets/screenshots/investigate.png)

The page joins the loaded records into transactions. The list on the left shows them; those with errors are red. **Problems**
hides the healthy ones. All views follow the same selection.

| View | Answers |
|---|---|
| **Waterfall** | What ran inside what, for how long, and which part decided the total time |
| **Sequence** | Who called whom, in which order, and what was tried again |
| **Service map** | Which services depend on each other, and where the errors are |
| **Timeline** | When something happened, by service, as a density map or in 3D |
| **Time machine** | What was known at a certain moment |

- A solid bar has a duration from the logs. A dashed bar shows only the time between records.
- Relationships by a shared identifier are *confirmed*. Those that follow only from order or from a rule are *inferred* and
  are drawn differently.

![Sequence diagram](assets/screenshots/sequence-diagram.png)

**Service map.** Click a service or a connection for details. Drag a service to place it. Give services the same group name to
show them as one. *Size* and *colour* can stand for records, errors, share of errors or duration.

![Service map](assets/screenshots/service-map.png)

**Timeline.** In 3D, drag to rotate, drag with Shift to move, and use the wheel to zoom. In 2D, drag over a range to zoom into
it. Click a column to list its records.

![Timeline in 3D](assets/screenshots/timeline-3d.png)

**Time machine.** The bar at the bottom replays the recorded events. **Ctrl+Space** starts and stops it, **Alt+Left** and
**Alt+Right** go one record back or forward, and the two *Error* buttons jump between errors.

![Time machine](assets/screenshots/time-machine.png)

## Clock Analysis

![Clock Analysis](assets/screenshots/clock-analysis.png)

When the clocks of two machines differ, an answer can seem to come before its question. This page (**Ctrl+L**) compares the clocks
behind the loaded records and estimates how far they are apart, with a range and the strength of the evidence. If you agree
with an offset, one click corrects the timeline; the records keep their original times.
[Clock analysis](clock-analysis.md) explains the method and its limits.

## Findings

![Findings](assets/screenshots/findings.png)

Ten checks look through the loaded records. They follow fixed rules, so the same records always give the same findings.

| Check | Finds |
|---|---|
| Slow operations and bottlenecks | Operations that take much longer than their usual duration |
| Retry storms and loops | One operation repeated many times in a transaction |
| Duplicate operations | The same text with the same key more than once |
| Error bursts | Sudden peaks of errors in a service |
| Failure propagation | The service in which the errors of a transaction appear first |
| New errors | Kinds of errors that appear after a quiet beginning |
| Deployment comparison | Changes in errors and durations between versions of a service |
| Missing log intervals | Gaps much longer than the usual pauses |
| Unusual message volume | Far more or far fewer messages of one kind than usual |
| Rare warnings and errors | Messages that occur only a few times among many records |

Every finding states its basis: **observed** (the records say it directly), **statistical** (a number is unusual) or
**suspected**. No check claims a root cause.

- Change the limits of each check, or switch it off, under **Checks**.
- **Message patterns** groups similar messages; `<*>` stands for the parts that differ.
- Tick a finding to include it in the report.

## Log Quality

![Log Quality](assets/screenshots/log-quality.png)

*Findings* looks for problems of your system. **Log Quality** (**Ctrl+Q**) looks for problems of its **logs**: missing times and
identifiers, errors without a stack trace, passwords in clear text, noise, and what you would miss in an investigation.

1. Choose the records, a way of reading and a [profile](log-quality.md#profiles), then press **Analyze**.
2. Follow the lost points from the overview to a finding, and from there to the original records.
3. Improve the logging, analyze new logs, and choose **Compare**.

The score follows a [documented formula](log-quality.md#how-the-score-is-calculated), and the
[rule catalog](quality-rules.md) explains each rule. Confidential values are always masked here, whatever the setting is.

## Error Analysis

![Error Analysis](assets/screenshots/error-analysis.png)

Errors are grouped by a fingerprint: the type of the exception plus the message and the stack trace without variable values.
Each group shows the number, the first and the last occurrence, a trend, and the identifiers it affected. Click an identifier
to follow it. *Ignore* hides a known error in this workspace; the records themselves are never changed.

## Correlation

![Correlation](assets/screenshots/correlation.png)

Enter a correlation, trace or span ID. All ticked sources are searched, and the records are put in order of time. Every record
says why it is there: *exact* or *heuristic*. Records without a timestamp are listed separately.

## Analytics and Compare

![Analytics](assets/screenshots/analytics.png)

**Analytics** summarises the loaded records: volume over time, levels, services, hosts, sources and the most frequent errors. A
line at the top says whether the numbers are exact or partial.

**Compare** puts two sources side by side, for example two servers or two versions: levels, period, and the errors that occur in
only one of them.

![Compare](assets/screenshots/compare.png)

## Notes and Report

**Notes** keeps findings, hypotheses and next steps with the workspace.

**Report** collects what you choose: marked findings, the selected transaction with its waterfall and sequence diagram, the
service map, the timeline, bookmarks, notes, query and pattern results, the log quality, and records. It is saved as PDF or as
an HTML file without scripts.

![Report](assets/screenshots/report.png)

## Definitions

Definitions belong to the workspace, and each kind can be exported and imported.

| Tab | Purpose |
|---|---|
| **Parser formats** | Describe a log format once, see the result on a sample, use it for any file source. See [formats.md](formats.md) |
| **Virtual fields** | Fields calculated from others, such as `upper(service)` or `regex_extract(message, "order (\w+)")` |
| **Correlation rules** | Say when records belong together although they share no trace ID |
| **Detection rules** | Your own checks. A rule is an LDQL query; every row is a finding |

## Settings

![Settings](assets/screenshots/settings.png)

| Setting | Default | Meaning |
|---|---|---|
| Maximum results per search | 200,000 | Limits memory. When it is reached, the result is marked incomplete |
| Query timeout per source | 300 s | 0 means no limit |
| Sources queried in parallel | 4 | |
| Search index of large files | 1,024 MB | Files over 8 MB are indexed while they are read; 0 switches this off |
| Timestamps without time zone | Local time | Can be changed for each source |
| Masking | Off, but on in reports | See [privacy-and-security.md](privacy-and-security.md) |

## Workspaces

A workspace holds sources, saved queries, bookmarks, notes, ignored errors and all definitions. Create one per system or per
incident. **File › Export workspace** writes it as JSON for a colleague; passwords and tokens are never part of it.

## Keyboard shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+K` | Quick access to pages and commands |
| `Ctrl+O` / `Ctrl+Shift+O` | Open files / open a folder |
| `F5` | Run what the current page does: search, query, pattern or analysis |
| `Esc` | Cancel |
| `Ctrl+E` | Export |
| `Ctrl+B` | Show or hide the side panel |
| `Ctrl+T` | Dark or light theme |
| `Ctrl+1` … `Ctrl+7` | Log Explorer, Error Analysis, Correlation, Sources, Analytics, Compare, Notes |
| `Ctrl+8`, `Ctrl+9`, `Ctrl+0` | Query, Patterns, Definitions |
| `Ctrl+I`, `Ctrl+J`, `Ctrl+R` | Investigate, Findings, Report |
| `Ctrl+L`, `Ctrl+Q` | Clock Analysis, Log Quality |
| `Ctrl+Enter`, `Ctrl+S` | Run, save (Query and Patterns) |
| `Ctrl+Shift+F` | Format the query |
| `Ctrl+Space`, `Alt+Left`, `Alt+Right` | Play or pause, previous, next record (Investigate) |
| `Shift` + wheel | Scroll sideways |
