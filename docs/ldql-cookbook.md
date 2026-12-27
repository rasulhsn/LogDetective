# LDQL cookbook

Queries to copy and change. The [reference](platform/ldql.md) lists every clause, function and rule.

A query is a pipeline: every line takes the rows of the line before it.

## Find records

Errors of the last day, newest first:

```sql
FROM all_sources
LAST 24h
WHERE level >= "Error"
ORDER BY timestamp DESC
LIMIT 500
```

Only two services, and a text that must not occur:

```sql
FROM all_sources
WHERE service IN ("orders", "payments")
  AND message CONTAINS "timeout"
  AND NOT message CONTAINS "health check"
```

One customer, whose number is in a nested field:

```sql
FROM all_sources
WHERE order.customer.id = 4711
SELECT timestamp, service, message
```

A fixed period:

```sql
FROM all_sources
SINCE "2026-12-01 10:00" UNTIL "2026-12-01 11:00"
WHERE level >= "Warning"
```

## Count and summarise

The most frequent errors, with first and last occurrence:

```sql
FROM all_sources
WHERE level >= "Error"
GROUP BY service, error_pattern
  AGGREGATE min(timestamp) AS first_seen, max(timestamp) AS last_seen
ORDER BY count DESC
LIMIT 100
```

Errors in intervals of five minutes:

```sql
FROM all_sources
WHERE level >= "Error"
GROUP BY bucket(timestamp, 5m) AS time, service
ORDER BY time
```

The slowest operations:

```sql
FROM all_sources
WHERE duration IS NOT NULL
GROUP BY service, template
  AGGREGATE percentile(duration, 95) AS p95, max(duration) AS slowest
ORDER BY p95 DESC
LIMIT 20
```

Services in which more than 5 % of the records are errors. `WHERE` after `GROUP BY` filters the groups:

```sql
FROM all_sources
LET failed = if(level >= "Error", 1, 0)
GROUP BY service AGGREGATE sum(failed) AS errors
LET share = errors / count
WHERE share > 0.05
ORDER BY share DESC
```

## Get values out of text

```sql
FROM all_sources
EXTRACT order_id FROM message USING REGEX "OrderId[=: ]+(\w+)"
WHERE order_id IS NOT NULL
GROUP BY order_id AGGREGATE max(level) AS worst_level
ORDER BY count DESC
```

If you need the value often, make it a virtual field under **Definitions**.

A number without a unit is not a duration. Convert it first:

```sql
FROM all_sources
WHERE ms(elapsed) > 500ms
```

## Follow requests through services

Requests that touched several services and contain an error:

```sql
FROM all_sources
CORRELATE BY correlation_id
WHERE service_count > 1 AND error_count > 0
ORDER BY duration DESC
LIMIT 100
```

## Find what did not happen

Orders that were received, but not paid and shipped within ten seconds:

```sql
FROM all_sources
SEQUENCE BY correlation_id WITHIN 10s
  "received" AS received
  THEN "Payment completed" AS paid
  THEN "shipped" AS shipped
  FIND INCOMPLETE
```

Payment and stock may finish in any order; the clocks differ by up to 100 ms:

```sql
FROM all_sources
SEQUENCE BY correlation_id WITHIN 10m TOLERANCE 100ms
  "order created" AS created
  THEN ALL OF ("payment" AS payment, "stock" AS stock)
  THEN "shipped" AS shipped
  FIND ANY
```

Operations that failed at least twice before they succeeded:

```sql
FROM all_sources
SEQUENCE BY correlation_id WITHIN 5m
  (level >= "Error") AS failure REPEAT 2 TO 20
  THEN "completed" AS success
  FIND COMPLETE
```

## A query as a permanent check

Under **Definitions › Detection rules**, every row of the query becomes a finding:

```sql
FROM all_sources
WHERE level >= "Error"
GROUP BY service
WHERE count > 100
```

## Common mistakes

| Mistake | Why | Better |
|---|---|---|
| `WHERE elapsed > 500ms` finds nothing | `elapsed` is a plain number | `ms(elapsed) > 500ms` |
| `a != 1` also returns records without `a` | A missing value is not equal to 1 | `a IS NOT NULL AND a != 1` |
| `LIMIT 10` returns different rows each time | Without an order, the fastest source comes first | Add `ORDER BY` before `LIMIT` |
| `http.status-code` is an error | `-` means minus | Write the name in backticks |
