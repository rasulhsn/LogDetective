# Log formats and parser profiles

## Recognised automatically

| Format | Details |
|---|---|
| Plain text | `2026-12-04 10:00:00.123 [ERR] …`, `ERROR …`, Microsoft console output (`fail: Category[0]`), headers with a time only, `key=value` pairs |
| JSON Lines, NDJSON | One object per line: Serilog CLEF, Elastic ECS, OpenTelemetry-style names and common aliases |
| JSON array | Read as a stream, whatever its size |
| CSV | Needs a header row; columns are assigned by name |
| IIS, W3C | Columns come from the `#Fields` lines, also when they change inside a file |
| OTLP JSON | Logs and traces exported by an OpenTelemetry Collector (as an OpenTelemetry source) |

Stack traces of .NET, Java and Python stay with their record. **Test connection** on the Sources page shows what was detected, why,
and which fields were found.

### Field names that are understood

| Field | Names in the log, for example |
|---|---|
| Time | `@t`, `@timestamp`, `timestamp`, `time`, `ts`, `datetime`, `created_at` |
| Level | `@l`, `level`, `severity`, `lvl`, `log.level`, `priority` |
| Message | `@m`, `message`, `msg`, `body`, `text`, `RenderedMessage` |
| Exception | `@x`, `exception`, `error.stack_trace`, `stack_trace`, `exc_info` |
| Trace and span | `trace_id`, `traceId`, `span_id`, `parent_span_id`, `@tr`, `@sp` |
| Correlation | `correlation_id`, `CorrelationId`, `X-Correlation-ID`, `RequestId`, `request_id` |
| Service, host | `service`, `service.name`, `app`, `application`; `host`, `hostname`, `MachineName` |

All other fields are kept and can be searched and queried by their own name.

### Times

- A time with an offset keeps it. Times are compared in UTC and shown in local time.
- A time without a zone is read as local time or UTC, depending on the source and the settings.
- A record without a time keeps its position in the file. A time is never made up.

## Parser profiles: your own format without code

![Parser profile](assets/screenshots/parser-profile.png)

Suppose a program writes this:

```text
01.12.2026 10:00:00 E orders: payment failed
at Shop.Pay()
01.12.2026 10:00:01 W orders: retrying
```

1. Open **Definitions** (**Ctrl+0**) › **Parser formats** and press **New**.
2. Choose the kind **Regex** and enter a pattern with named groups:

   ```text
   ^(?<timestamp>\S+ \S+) (?<lvl>\w) (?<service>\S+): (?<message>.*)$
   ```

3. Groups with a standard name (`timestamp`, `level`, `message`, `service`, `trace_id`…) need nothing else. `lvl` is not one of
   them, so assign it to `level`.
4. Enter the date format `dd.MM.yyyy HH:mm:ss` and the level names `E = Error` and `W = Warning`.
5. Paste a sample. The table shows at once what is understood. The second line of the sample does not start a record, so it is
   joined to the first.
6. **Save**, open the source, and choose the profile as its **Format**.

| Kind | Use it for | You describe |
|---|---|---|
| Regex | Any text | A pattern with named groups, optionally a pattern for the first line of a record |
| JSON | JSON with unusual or nested names | Which path becomes which field |
| XML | XML files | The element that holds one record, and which value becomes which field |

Profiles can be exported and shared. Slow regular expressions are stopped, and the result is then marked incomplete.

A format that a profile cannot describe can be added with a [plugin](extending.md#a-parser-for-a-file-format).
