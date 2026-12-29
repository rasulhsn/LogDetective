# LDQL: Log Detective Query Language

LDQL is a read-only language for searching and analysing logs from any source. A query is a **pipeline**: each clause
takes the rows produced by the clause before it.

```sql
FROM all_sources
LAST 24h
WHERE level >= "Error" AND message CONTAINS "timeout"
GROUP BY service, error_pattern AGGREGATE max(timestamp) AS latest
WHERE count > 10
ORDER BY count DESC
LIMIT 100
```

## Grammar (EBNF)

```ebnf
query      = [ "FROM" sources ] { clause } ;
sources    = "all_sources" | source { "," source } ;
source     = identifier | string ;

clause     = last | since | extract | let | where | correlate | sequence | group | select | order | limit ;
last       = "LAST" duration ;
since      = "SINCE" string [ "UNTIL" string ] ;
extract    = "EXTRACT" name "FROM" field "USING" ( "REGEX" | "JSONPATH" ) string ;
let        = "LET" name "=" expr { "," name "=" expr } ;
where      = "WHERE" expr ;
correlate  = "CORRELATE" "BY" field { "," field } [ "WITHIN" duration ] ;
group      = "GROUP" "BY" item { "," item } [ "AGGREGATE" item { "," item } ] ;
select     = "SELECT" item { "," item } ;
order      = "ORDER" "BY" expr [ "ASC" | "DESC" ] { "," expr [ "ASC" | "DESC" ] } ;
limit      = "LIMIT" integer ;
item       = expr [ "AS" name ] ;

sequence   = "SEQUENCE" "BY" field { "," field } { option } steps "FIND" outcome ;
option     = "WITHIN" duration | "TOLERANCE" duration | "OVERLAPPING" | "STRICT" ;
steps      = step { "THEN" step } ;
step       = event | "ALL" "OF" "(" steps { "," steps } ")" | "ANY" "OF" "(" steps { "," steps } ")" ;
event      = [ "OPTIONAL" | "NOT" ] ( string | "(" expr ")" ) [ "AS" name ]
             [ "REPEAT" integer [ "TO" integer ] ] [ "WITHIN" duration ] ;
outcome    = "ANY" | "COMPLETE" | "INCOMPLETE" | "TIMEOUT" | "OPEN" | "OUT_OF_ORDER" | "DUPLICATE" | "VIOLATED" ;

expr       = or ;
or         = and { "OR" and } ;
and        = not { "AND" not } ;
not        = "NOT" not | comparison ;
comparison = sum [ compare_op sum
                 | [ "NOT" ] "IN" "(" expr { "," expr } ")"
                 | [ "NOT" ] "BETWEEN" sum "AND" sum
                 | "IS" [ "NOT" ] "NULL" ] ;
compare_op = "=" | "==" | "!=" | "<>" | "<" | "<=" | ">" | ">=" |
             [ "NOT" ] ( "CONTAINS" | "MATCHES" | "STARTS" "WITH" | "ENDS" "WITH" ) ;
sum        = product { ( "+" | "-" ) product } ;
product    = unary { ( "*" | "/" | "%" ) unary } ;
unary      = "-" unary | primary ;
primary    = literal | call | field | "(" expr ")" ;
call       = name "(" [ expr { "," expr } ] ")" ;
field      = name { "." name | "[" integer "]" } ;
literal    = string | number | duration | "TRUE" | "FALSE" | "NULL" ;
```

Keywords are case-insensitive. `-- comment` and `/* comment */` are ignored. Names that contain other characters are
written in backticks: `` `http.status-code` ``. Strings use `"` or `'`. Only `\\`, `\"`, `\'`, `\n`, `\r` and `\t` are
escapes; any other backslash is kept, so `"\d+"` is a usable regex. Durations are `500ms`, `30s`, `5m`, `2h`, `7d`.

## Fields

| Field | Meaning |
|---|---|
| `timestamp`, `level`, `message`, `raw` | time, normalized level, message, original text |
| `corrected_timestamp` | `timestamp` with the clock corrections of the workspace; see [clock analysis](../clock-analysis.md) |
| `service`, `host`, `environment`, `source` | origin; `source` is the source's name |
| `trace_id`, `span_id`, `parent_span_id`, `correlation_id` | identifiers |
| `exception_type`, `exception_message`, `stack_trace` | exception |
| `error_pattern` | error with variable values removed; null for records that are not errors |
| `template` | message with variable values removed |
| `is_malformed`, `record_id` | parsing state, record id |

Names ignore case and underscores (`correlationId` = `correlation_id`). Any other name is a source field, including
nested ones: `order.items[0].sku`. A key that literally contains dots wins over a nested path. The workspace's virtual
fields can be used like any other field.

`FROM all_sources` means every enabled source of the workspace. `trace_id`, `span_id`, `parent_span_id` and
`correlation_id` hold the value that the parser or column mapping put there. They never fall back to a source field of a
similar name, because a server could not search for it.

## Functions

| Group | Functions |
|---|---|
| Text | `lower`, `upper`, `trim`, `length`, `substring(text, start, [length])`, `replace(text, old, new)`, `concat(value, …)` |
| Extraction | `regex_extract(text, pattern)`: the group named `value`, or the first group; `json_extract(json, path)` |
| Conversion | `text`, `number`, `time`; `ms`, `seconds`, `minutes`: a number as a duration; `to_ms`: a duration as a number |
| Numbers | `abs`, `round(number, [decimals])` |
| Time | `bucket(time, size)`: start of the interval; `hour`, `weekday`: in local time; `now()`: start of the query |
| Choice | `coalesce(value, …)`, `if(condition, then, [else])` |

Aggregates for `GROUP BY`: `count([value])`, `sum`, `avg`, `min`, `max`, `distinct(value)`, `percentile(number, percent)`.
Missing values are ignored.

## Semantics

- **Missing values.** Logic has two values. A comparison with a missing value is false, so `NOT (a = 1)` and `a != 1`
  are true when `a` is missing. Use `IS NULL` to test for it.
- **Text** comparisons ignore case. `==` is case-sensitive. `MATCHES` ignores case.
- **Numbers in text.** A source field that holds text is compared as a number when the other side is a number and the
  text is one. Values that still differ in type are simply not equal; with `<` and `>` they do not match either, and the
  result says how many of these there were.
- **Levels** are ordered: `level >= "Warning"`. An unknown level never satisfies `<` or `>`. Misspelt levels are errors.
- **Times** are instants. A time without a zone is local time.
- **Bare numbers are not durations.** `elapsed > 500ms` needs `ms(elapsed) > 500ms` when `elapsed` is a number.
- **Order.** Without `ORDER BY`, rows arrive in the order sources deliver them; `LIMIT` alone returns *some* rows.

`CORRELATE BY` returns one row per value: the fields, `count`, `duration`, `start_time`, `end_time`, `services`,
`service_count`, `sources`, `source_count`, `error_count`. With `WITHIN`, a gap longer than the duration starts a new
group. Records without the field are left out and counted. `duration` is the time between the first and last *observed*
records, not a measured span.

`GROUP BY` returns the grouping fields, `count` and the aggregates.

`SEQUENCE` returns one row per observed sequence: the fields, `outcome`, `steps_seen`, `steps_expected`, `missing`,
`issues`, `duration`, `start_time`, `end_time`. A quoted step means `message CONTAINS`. *Missing* means the event was not
observed in the records that were searched. `OPEN` means the data ends before the time limit, so the outcome is undecided.

| Option | Effect |
|---|---|
| `WITHIN d` | Longest time from the first to the last event. Later events are reported as late. |
| `TOLERANCE d` | Events that are out of order by at most this time count as in order, for clocks that differ slightly. |
| `OVERLAPPING` | A new first event starts another sequence although the previous one has not finished. |
| `STRICT` | Records of the group that match no step are reported as unexpected. |

## Limits and safety

LDQL can only read. It cannot run code, shell commands or native database statements. A query has a time limit, a scan
limit (10 million records), a limit on groups (200,000), on records held in memory (1 million) and on rows (the result limit in
Settings). `distinct` and `percentile` use at most 2 million values per query. Reaching a limit never fails silently: the
result is marked incomplete, with the reason. Regular expressions use a linear-time engine; patterns that need
backtracking run with a short timeout.
