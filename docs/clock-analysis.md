# Clock analysis

Logs of several machines are only in the right order when their clocks agree. **Clock Analysis** (`Ctrl+L`) compares the
clocks behind the records in the Log Explorer, says how sure it is, and can show a corrected timeline. The records themselves
are never changed.

## Use it

1. Search in the Log Explorer over at least two services that work together.
2. Open **Clock Analysis**. The table lists every clock with its estimated offset, the possible range and the evidence.
3. Select a clock. **Original and corrected times** shows one transaction both ways.
4. Open **Findings** to read how a number was calculated and what it does not prove. **Open original records** shows the
   records behind it.
5. If you agree, choose **Use suggestion**, or type your own value such as `-850ms` and choose **Apply**.

**Show estimated times** switches every view between original and estimated times without deleting the corrections.
**Reset** removes one correction and **Reset all** removes every one. Corrections are saved in the workspace.

## What is compared

Only records with a stated relationship are compared. Records that merely happen at a similar time say nothing about clocks.

| Relationship | What it shows |
|---|---|
| A client span and its server span (`span.kind`) | Both limits of the offset |
| A span inside its parent span, kind unknown | Both limits, if the parent waited |
| "Request sent", "received", "response sent" and "received" records of one transaction | Both limits |
| A sent and a received message with the same message ID | One limit |
| A record that names its cause (`causation_id`) | One limit |
| A directed correlation rule of your own | One limit |

Under **Settings** you choose what has a clock of its own (service, source or host), the reference, and the LDQL conditions that
recognize the records of requests and messages. The defaults know the messages of ASP.NET Core and the messaging fields of
OpenTelemetry.

## How an offset is calculated

A cause comes before its effect. If the effect *seems* to come first, the clocks differ. How much they differ is another
question, because the time that a message needs is unknown:

    observed difference = offset + delay,   delay ≥ 0

- **One direction** gives only a limit. The result then says "at least" and has no value.
- **Both directions** enclose the offset. If a request is sent at *a₁* and arrives at *b₁*, and the response is sent at *b₂* and
  arrives at *a₂*, the offset of *b* lies between *b₂ − a₂* and *b₁ − a₁*. The Network Time Protocol uses the same idea.

From all samples of two clocks:

1. The middle of each range is taken. Their **median** is the first estimate, and the **median absolute deviation** (scaled by
   1.4826) says how much they vary.
2. A sample is **rejected** when its range is more than four deviations away from the model.
3. The remaining ranges are intersected. The intersection is the **possible range**; the estimate always lies inside it. When no
   single offset fits every sample, the range is their spread, and the explanation says so.
4. Timestamps are assumed to be cut off at their precision, so the ranges are widened by one unit of each clock.
5. With at least 20 samples over at least one minute, a **drift** (Theil–Sen slope) and a **sudden change** are tried. Either
   replaces the constant offset only when it leaves less than half of the unexplained rest.

Clocks without common records are compared over others, for example gateway → orders → billing. The ranges add up and the weakest
evidence counts. Clocks that are not connected at all are shown as groups that **cannot be compared**.

The automatic **reference** is the clock that agrees with most others. This is a choice and not a proof: only differences can be
observed. Choose the reference yourself when you know a machine whose time is right.

## Evidence levels

| Level | Criteria |
|---|---|
| **Strong** | At least 30 requests with a response, at most 10 % rejected samples, and a range whose half is at most 50 % of the offset |
| **Moderate** | At least 10 samples that enclose the offset with at most 25 % rejected; or at least 30 contradictions in one direction that make up 90 % of the samples |
| **Weak** | At least 3 samples that rule out equal clocks or limit the offset from both sides |
| **Insufficient** | Everything else. No offset is claimed |

Differences of up to 5 ms are never reported. A correction is suggested only for a constant offset with a value and at least
moderate evidence.

Findings about a single source, such as a missing time zone, count the records in which it was seen: 30 for strong, 10 for
moderate.

## What is told apart

| Finding | Meaning |
|---|---|
| Clock offset | The samples rule out equal clocks |
| Clock drift | The offset grows evenly |
| Sudden change | The offset changes once, or the time of a file jumps back and stays there |
| Time zone | The offset is a multiple of 15 minutes, at least 30 minutes, within 2 minutes |
| Zone not stated | The original text has a time without an offset. The reader had to assume one |
| Precision | Timestamps in whole seconds next to clocks with milliseconds |
| Reading of timestamps | The text contains a time that was not read. This is a matter of the parser |
| Order of writing | Single records are late, and the file goes on normally. This is not a clock |
| Late arrival | A collector received the record more than a minute after its time |
| Negative duration | One record states an end before its start |
| Not enough evidence | The order is contradicted, but no offset can be concluded |
| Not comparable | There is no relationship with the other clocks |

## Which time is used where

The original timestamp always stays in the record. The corrected time is calculated from it whenever a view asks, so a correction
cannot be applied twice.

| Place | Time |
|---|---|
| Waterfall, sequence, transactions, service map, timeline, time machine | Corrected, while **Show estimated times** is on |
| Durations inside one record | As logged; one clock measured them |
| Durations between records of a transaction | Corrected |
| Log Explorer: sorting, time filter, live tail | Original |
| LDQL `timestamp`, `LAST`, `SINCE`, `SEQUENCE BY` | Original |
| LDQL `corrected_timestamp` | Corrected; equal to `timestamp` without a correction |
| Findings, error analysis, analytics, comparison | Original |
| Exported records | Original |
| Reports | Transaction and timeline as in the views, with a warning. Lists show the original time first and the corrected time below |

The names of the service, the source and the host of a record are tried in this order, and only the first correction with a
matching name is used.

```ldql
FROM all_sources
WHERE service IN ("orders", "payments")
SELECT timestamp, corrected_timestamp, service, message
ORDER BY corrected_timestamp
```

## Limits

- An estimate assumes nothing about the network, but its middle does: when the way there takes much longer than the way back, the
  true offset is near the edge of the range.
- One service on several hosts has several clocks. Group by **Host** when the logs name the host.
- A jump *forward* inside one file looks like a pause and is not reported.
- One correction per clock cannot repair a drift or a sudden change. Nothing is suggested in these cases.
- When a transaction has several requests between the same services and no spans, its records do not say which response belongs to
  which request. Such exchanges are left out and counted in a note.
- The analysis sees the loaded records only. A partial search has fewer samples.
