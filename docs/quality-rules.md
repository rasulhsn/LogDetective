# Rules of the log quality analysis

All 112 rules and 10 profiles of [Log Quality](log-quality.md). This page is created from the application; a test keeps both equal.

How to read it:

- **Tolerated** is the affected share that costs nothing, and **0 points** the share from which on the rule scores nothing. See [how the score is calculated](log-quality.md#how-the-score-is-calculated).
- **Weight** is the share of the rule in its category. **At most** is its best score as soon as one record is affected.
- **Basis**: a *requirement* is demanded by the named document. *Advice* builds on it. Everything else is a recommendation of Log Detective.
  All limits and weights are our own; no document defines them.
- *Interprets*: the rule draws a conclusion from texts or names, so it can be wrong. Its confidence is lower.
- Every number can be changed in a [profile](log-quality.md#make-your-own).

- [Timestamps](#timestamps) (12 rules)
- [Structure and schema](#structure-and-schema) (16 rules)
- [Correlation](#correlation) (13 rules)
- [Errors and exceptions](#errors-and-exceptions) (10 rules)
- [Levels](#levels) (8 rules)
- [Security and privacy](#security-and-privacy) (15 rules)
- [Volume and noise](#volume-and-noise) (10 rules)
- [Messages and context](#messages-and-context) (19 rules)
- [Investigation readiness](#investigation-readiness) (9 rules)
- [Profiles](#profiles)

## Timestamps

| Rule | Finds | Severity | Weight | Tolerated | 0 points |
|---|---|---|---:|---:|---:|
| [TIME-001](#time-001-records-without-a-time) | Records without a time | High | 3 | 0 % | 50 % |
| [TIME-002](#time-002-times-that-cannot-be-read) | Times that cannot be read | High | 2 | 0 % | 30 % |
| [TIME-003](#time-003-times-without-a-time-zone) | Times without a time zone | Medium | 2 | 0 % | 100 % |
| [TIME-004](#time-004-times-with-and-without-a-time-zone-in-one-service) | Times with and without a time zone in one service | High | 1 | 0 % | 20 % |
| [TIME-005](#time-005-different-time-formats-in-one-service) | Different time formats in one service | Low | 1 | 0 % | 50 % |
| [TIME-006](#time-006-ambiguous-dates) | Ambiguous dates | High | 2 | 0 % | 20 % |
| [TIME-007](#time-007-times-that-are-not-precise-enough) | Times that are not precise enough | Medium | 1 | 0 % | 100 % |
| [TIME-008](#time-008-implausible-times) | Implausible times | High | 1 | 0 % | 10 % |
| [TIME-009](#time-009-many-records-with-exactly-the-same-time) | Many records with exactly the same time | Low | 1 | 5 % | 60 % |
| [TIME-010](#time-010-records-out-of-order) | Records out of order | Low | 1 | 1 % | 30 % |
| [TIME-011](#time-011-clocks-that-do-not-agree) | Clocks that do not agree | High | 2 | 0 % | 50 % |
| [TIME-012](#time-012-records-that-arrive-late) | Records that arrive late | Low | 1 | 1 % | 50 % |

### TIME-001 Records without a time

The record contains no time at all.

- **Counts:** records. Records that could be read
- **Why it matters:** Without a time a record cannot be put in order with others, so it appears in no timeline and no period that you search.
- **Advice:** Let the logging library write a time with every record. Configure it once in the output format instead of in the messages.
- **Basis:** advice, [OpenTelemetry Logs Data Model](https://opentelemetry.io/docs/specs/otel/logs/data-model/)
- **Remarks:** related: TIME-002

### TIME-002 Times that cannot be read

The record contains something that looks like a time, but it was not recognised as one.

- **Counts:** records. Records that contain a time
- **Why it matters:** The record is treated as if it had no time. Other tools that read the logs will have the same difficulty with an unusual format.
- **Advice:** Write times in the format of RFC 3339, for example 2026-03-01T12:30:15.250Z. If you cannot change the format, describe it in a parser profile: then this is only a limit of the reader.
- **Basis:** advice, [RFC 3339, Date and Time on the Internet](https://www.rfc-editor.org/rfc/rfc3339)
- **Remarks:** related: TIME-001, TIME-006

### TIME-003 Times without a time zone

The time says neither UTC nor an offset.

- **Counts:** records. Records with a time as text
- **Why it matters:** The reader has to guess the zone. A wrong guess moves the records by hours, and in autumn one hour exists twice.
- **Advice:** Write times in UTC with a Z at the end, or with their offset.
- **Basis:** requirement, [RFC 3339, Date and Time on the Internet](https://www.rfc-editor.org/rfc/rfc3339)
- **Remarks:** related: TIME-004

### TIME-004 Times with and without a time zone in one service

Some records of a service state the zone of their time and others do not.

- **Counts:** records. Records of services that write times as text
- **Why it matters:** Two records of the same moment can appear hours apart, although they come from the same service.
- **Advice:** Use the same output format for all destinations and libraries of the service.
- **Basis:** recommendation of Log Detective
- **Remarks:** related: TIME-003

### TIME-005 Different time formats in one service

A service writes its times in more than one format. Different zones are counted by another rule.

- **Counts:** records. Records of services that write times as text
- **Why it matters:** Every reader needs a rule for each format, and a format that nobody expected is lost without a message.
- **Advice:** Agree on one format, best that of RFC 3339, and set it in one place.
- **Basis:** advice, [RFC 3339, Date and Time on the Internet](https://www.rfc-editor.org/rfc/rfc3339)
- **Remarks:** related: TIME-004

### TIME-006 Ambiguous dates

Day and month are both numbers up to 12, so the date can be read in two ways: 03/04 is in March or in April.

- **Counts:** records. Records with a time as text
- **Why it matters:** The date may already have been read the wrong way round. Nothing in the record shows it.
- **Advice:** Write the year first: 2026-04-03. Until then, state the format in a parser profile.
- **Basis:** advice, [RFC 3339, Date and Time on the Internet](https://www.rfc-editor.org/rfc/rfc3339)
- **Remarks:** related: TIME-002

### TIME-007 Times that are not precise enough

No record of the service has a finer time than, for example, whole seconds.

- **Counts:** records. Records with a time, of services with enough records
- **Why it matters:** Records of the same second have no order. Durations and causes within a request cannot be seen.
- **Advice:** Write at least milliseconds.
- **Basis:** recommendation of Log Detective
- **Remarks:** own settings: required precision (1ms)

### TIME-008 Implausible times

The time is in the future, or longer ago than the software can be.

- **Counts:** records. Records with a time
- **Why it matters:** Such records are outside of every period that you search. They often come from a clock that was never set or from a wrong unit.
- **Advice:** Check the clock of the host and the unit of numeric times: seconds, milliseconds or nanoseconds since 1970.
- **Basis:** recommendation of Log Detective
- **Remarks:** own settings: tolerated future (10m), oldest plausible age (20 years); related: TIME-011

### TIME-009 Many records with exactly the same time

A long series of records in a row has the same time, although the service writes fractions of a second.

- **Counts:** records. Records of services that write fractions of a second
- **Why it matters:** The time may be that of writing a whole batch and not that of the events. Order and durations inside of the batch are then wrong.
- **Advice:** Set the time when the event happens, not when a buffer is written.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: longest series (50); related: TIME-007

### TIME-010 Records out of order

A record is older than one that stands before it in the same file.

- **Counts:** records. Records with a time from files, where the order of writing is known
- **Why it matters:** Reading the file from top to bottom gives a wrong picture. Several threads or processes that write to one file are the usual reason.
- **Advice:** Let one process write each file, or use a sequence number. A sudden jump back can also be a changed clock; look at the clock analysis.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: tolerance (1s); related: TIME-011

### TIME-011 Clocks that do not agree

The records of shared operations are only possible when the clock of one service is ahead of the other.

- **Counts:** services. Services whose clocks can be compared through shared requests or messages
- **Why it matters:** An effect can appear before its cause. Durations between services are wrong by the difference.
- **Advice:** Synchronize the clocks of the hosts (NTP or PTP). For logs that exist already, set a correction in the clock analysis; the original times are kept.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: smallest difference (100ms); related: TIME-008, TIME-010

### TIME-012 Records that arrive late

The collector received the record long after the event.

- **Counts:** records. Records that also contain the time when a collector received them
- **Why it matters:** An alert or a live view misses the event. A search right after an incident is incomplete without showing it.
- **Advice:** Reduce buffers and check the connection between the application and the collector.
- **Basis:** advice, [OpenTelemetry Logs Data Model](https://opentelemetry.io/docs/specs/otel/logs/data-model/)
- **Remarks:** own settings: tolerated delay (1m)

## Structure and schema

| Rule | Finds | Severity | Weight | Tolerated | 0 points |
|---|---|---|---:|---:|---:|
| [STR-001](#str-001-records-without-fields) | Records without fields | Medium | 3 | 0 % | 100 % |
| [STR-002](#str-002-damaged-records) | Damaged records | High | 3 | 0 % | 10 % |
| [STR-003](#str-003-one-piece-of-information-under-several-names) | One piece of information under several names | Medium | 2 | 0 % | 30 % |
| [STR-004](#str-004-mixed-ways-to-write-field-names) | Mixed ways to write field names | Low | 1 | 5 % | 60 % |
| [STR-005](#str-005-fields-with-changing-types) | Fields with changing types | High | 2 | 0 % | 25 % |
| [STR-006](#str-006-missing-expected-fields) | Missing expected fields | Medium | 3 | 0 % | 100 % |
| [STR-007](#str-007-values-of-an-unexpected-type) | Values of an unexpected type | Medium | 1 | 0 % | 20 % |
| [STR-008](#str-008-fields-that-are-mostly-empty) | Fields that are mostly empty | Low | 1 | 5 % | 60 % |
| [STR-009](#str-009-the-same-name-twice-in-one-object) | The same name twice in one object | Medium | 1 | 0 % | 20 % |
| [STR-010](#str-010-nested-objects-without-a-fixed-form) | Nested objects without a fixed form | Low | 1 | 0 % | 60 % |
| [STR-011](#str-011-fields-that-appear-or-disappear) | Fields that appear or disappear | Low | 1 | 0 % | 30 % |
| [STR-012](#str-012-instances-of-a-service-that-write-different-fields) | Instances of a service that write different fields | Low | 1 | 0 % | 30 % |
| [STR-013](#str-013-values-used-as-field-names) | Values used as field names | Medium | 1 | 0 % | 50 % |
| [STR-014](#str-014-json-inside-of-a-text) | JSON inside of a text | Medium | 1 | 0 % | 40 % |
| [STR-015](#str-015-structured-and-plain-records-in-one-service) | Structured and plain records in one service | Medium | 1 | 0 % | 40 % |
| [STR-016](#str-016-values-only-in-the-message) | Values only in the message | Medium | 3 | 0 % | 100 % |

### STR-001 Records without fields

The record is text only. It contains neither JSON nor columns nor name=value pairs.

- **Counts:** records. Records that could be read
- **Why it matters:** Values can only be searched as text. Grouping by customer, status or duration needs a pattern for every message.
- **Advice:** Write JSON, or at least name=value pairs. Logging libraries can do this without a change of the messages. A profile for old applications does not demand it.
- **Basis:** advice, [OpenTelemetry Logs Data Model](https://opentelemetry.io/docs/specs/otel/logs/data-model/)
- **Remarks:** related: STR-016

### STR-002 Damaged records

The record is not valid in its own format, for example JSON that ends in the middle.

- **Counts:** records. Records in a structured format
- **Why it matters:** The fields of the record are lost. Damaged records are often the last ones before a crash, which are needed most.
- **Advice:** Let one logging library write the whole line. Look for output that is written past the library, for lines that are cut by a transport, and for processes that share a file.
- **Basis:** requirement, [RFC 8259, The JSON Data Interchange Format](https://www.rfc-editor.org/rfc/rfc8259)

### STR-003 One piece of information under several names

Fields differ only in upper case, underscores or dashes, or different names are used for the same well-known information.

- **Counts:** fields. All observed fields
- **Why it matters:** A search for user\_id does not find records with userId. Reports show only a part without a hint that something is missing.
- **Advice:** Agree on one name per piece of information. The semantic conventions of OpenTelemetry are a good start. Until the logs are changed, add aliases to the profile.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)
- **Remarks:** related: STR-004

### STR-004 Mixed ways to write field names

Some names are written like orderId, others like order\_id or OrderId.

- **Counts:** fields. Fields whose name consists of several words or begins with an upper-case letter
- **Why it matters:** Nobody can guess the name of a field, so queries are slow to write and easy to get wrong.
- **Advice:** Choose one way and set it in the naming policy of the serializer.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; related: STR-003

### STR-005 Fields with changing types

The same field contains, for example, a number in some records and a text in others.

- **Counts:** fields. All fields with values
- **Why it matters:** Many log stores reject the record or drop the field. Comparisons and sums become wrong or impossible.
- **Advice:** Give the field one type. Use two names when two different things are meant.
- **Basis:** recommendation of Log Detective
- **Remarks:** related: STR-007

### STR-006 Missing expected fields

The profile expects a field that the record does not contain. Well-known fields such as the service name have their own rules.

- **Counts:** records. Records of services for which the profile lists expected fields
- **Why it matters:** Searches and reports that rely on the field leave the record out.
- **Advice:** Add the field where the record is written, best in one place for the whole operation (a scope or a logging context).
- **Basis:** recommendation of Log Detective

### STR-007 Values of an unexpected type

The profile states the type of a field, and the logs contain another one.

- **Counts:** values. Values of fields for which the profile states a type
- **Why it matters:** What the team agreed on does not hold, so reports that rely on it are wrong.
- **Advice:** Correct the type where the field is written, or the expectation in the profile.
- **Basis:** recommendation of Log Detective
- **Remarks:** related: STR-005

### STR-008 Fields that are mostly empty

The field is written, but its value is usually null or empty.

- **Counts:** fields. Fields that occur often enough
- **Why it matters:** Empty fields cost space and hide whether the value is unknown, does not apply or was forgotten.
- **Advice:** Leave the field out when there is no value. Check whether the value is set too late.
- **Basis:** recommendation of Log Detective
- **Remarks:** own settings: tolerated share of empty values (50 %)

### STR-009 The same name twice in one object

A JSON object contains a name more than once.

- **Counts:** records. Records in JSON
- **Why it matters:** Readers keep only one of the values, and not all of them the same one. The other value is lost without a message.
- **Advice:** Find out which part of the logging adds the field a second time. A scope and a message often use the same name.
- **Basis:** advice, [RFC 8259, The JSON Data Interchange Format](https://www.rfc-editor.org/rfc/rfc8259)

### STR-010 Nested objects without a fixed form

An object has other members from record to record, and no form is clearly the usual one.

- **Counts:** fields. Fields that contain objects
- **Why it matters:** Nobody can rely on a member of the object, and log stores create a column for each of them.
- **Advice:** Write only the members that are needed, under fixed names, instead of whole objects.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: smallest share of the usual form (50 %), smallest number of forms (5); related: STR-013

### STR-011 Fields that appear or disappear

A field that is usual in one part of the logs does not occur in another part of the same service.

- **Counts:** fields. Fields of services with enough structured records
- **Why it matters:** Queries work for one period and return nothing for another. A new version of the application is a common reason and can be intended.
- **Advice:** Keep old names for a while when a field is renamed, and write the version of the application into every record.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; related: STR-012

### STR-012 Instances of a service that write different fields

A field is usual on one host and missing on another one of the same service.

- **Counts:** fields. Fields of services that run on several hosts
- **Why it matters:** The instances probably run with different versions or settings. Results depend on which instance handled a request.
- **Advice:** Compare the version and the logging configuration of the hosts.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; related: STR-011

### STR-013 Values used as field names

An object has a very large number of different members. Their names are probably values, such as customer numbers.

- **Counts:** fields. All observed fields
- **Why it matters:** Log stores create a column for each name until a limit is reached, and then reject new fields.
- **Advice:** Write a list of pairs, or a fixed field for the name and one for the value.
- **Basis:** recommendation of Log Detective
- **Remarks:** own settings: largest number of members (100); related: STR-010

### STR-014 JSON inside of a text

A message or a text field contains JSON as text.

- **Counts:** records. Records that could be read
- **Why it matters:** The values inside cannot be searched as fields, and the escaped text is hard to read.
- **Advice:** Pass the object to the logging library as a value instead of turning it into text first.
- **Basis:** recommendation of Log Detective

### STR-015 Structured and plain records in one service

A service writes structured records and, between them, lines of plain text.

- **Counts:** records. Records of services that write structured records
- **Why it matters:** The plain lines are missing in every search that uses fields. They often come from a library, from the start of the process or from a crash.
- **Advice:** Redirect the output of libraries and of the runtime to the same logging library.
- **Basis:** recommendation of Log Detective
- **Remarks:** related: STR-001

### STR-016 Values only in the message

The record is structured, but the values of the message are not available as fields.

- **Counts:** records. Structured records whose message contains a number or a quoted value
- **Why it matters:** You can read "Order 4711 completed", but you cannot ask for all records of order 4711 or count the orders.
- **Advice:** Pass values as named parameters of the message instead of putting them into the text.
- **Basis:** recommendation of Log Detective
- **Remarks:** related: STR-001

## Correlation

| Rule | Finds | Severity | Weight | Tolerated | 0 points |
|---|---|---|---:|---:|---:|
| [COR-001](#cor-001-records-without-an-identifier) | Records without an identifier | High | 4 | 0 % | 100 % |
| [COR-002](#cor-002-trace-id-is-missing) | Trace ID is missing | Medium | 2 | 0 % | 100 % |
| [COR-003](#cor-003-span-id-is-missing) | Span ID is missing | Medium | 2 | 0 % | 100 % |
| [COR-004](#cor-004-trace-ids-in-another-format) | Trace IDs in another format | Medium | 1 | 0 % | 50 % |
| [COR-005](#cor-005-identifiers-without-a-value) | Identifiers without a value | Medium | 2 | 0 % | 20 % |
| [COR-006](#cor-006-identifiers-that-are-used-for-too-long) | Identifiers that are used for too long | Medium | 1 | 0 % | 20 % |
| [COR-007](#cor-007-spans-whose-parent-was-not-found) | Spans whose parent was not found | Low | 1 | 5 % | 80 % |
| [COR-008](#cor-008-operations-with-several-trace-ids) | Operations with several trace IDs | High | 2 | 0 % | 60 % |
| [COR-009](#cor-009-services-that-share-no-identifier-with-others) | Services that share no identifier with others | Medium | 2 | 0 % | 100 % |
| [COR-010](#cor-010-messages-without-a-message-id) | Messages without a message ID | Medium | 1 | 0 % | 100 % |
| [COR-011](#cor-011-causation-id-is-missing) | Causation ID is missing | Medium | 2 | 0 % | 100 % |
| [COR-012](#cor-012-contradicting-parents) | Contradicting parents | Medium | 1 | 0 % | 20 % |
| [COR-013](#cor-013-services-without-any-identifier) | Services without any identifier | High | 3 | 0 % | 100 % |

### COR-001 Records without an identifier

The record belongs to an operation but names neither a trace, a correlation, a request nor a message.

- **Counts:** records. Records that belong to a request, a message or a job. Records of a starting or stopping application do not count. Errors have their own rule
- **Why it matters:** The record cannot be connected with the others of the same request. In parallel processing nobody can tell which request it belongs to.
- **Advice:** Put the identifier into the logging context at the start of the request or message, so that every record of it carries the identifier.
- **Basis:** advice, [W3C Trace Context](https://www.w3.org/TR/trace-context/)
- **Remarks:** related: ERR-007, COR-002, COR-013

### COR-002 Trace ID is missing

The profile expects trace\_id, and the record does not have it.

- **Counts:** records. Records that belong to a request, a message or a job. Records of a starting or stopping application do not count. Only records with another identifier. The profile must expect the field
- **Why it matters:** The trace ID is what tracing tools and other services know. Another identifier does not lead there.
- **Advice:** Take the trace ID of the current activity or span into every record.
- **Basis:** advice, [W3C Trace Context](https://www.w3.org/TR/trace-context/)
- **Remarks:** related: COR-001

### COR-003 Span ID is missing

The profile expects span\_id, and the record does not have it.

- **Counts:** records. Records with a trace ID. The profile must expect the field
- **Why it matters:** The record belongs to a trace, but to no step of it. A waterfall cannot show where it was written.
- **Advice:** Write the ID of the current span next to the trace ID. Integrations of OpenTelemetry do both.
- **Basis:** advice, [OpenTelemetry Logs Data Model](https://opentelemetry.io/docs/specs/otel/logs/data-model/)
- **Remarks:** related: COR-001

### COR-004 Trace IDs in another format

The trace ID or span ID does not have the agreed format.

- **Counts:** records. Records with a trace ID or a span ID
- **Why it matters:** Tools for traces ignore or reject the identifier, and the same trace has different names in different services.
- **Advice:** Use identifiers of the W3C Trace Context: 32 hexadecimal digits for a trace and 16 for a span. If your system uses another format, enter it in the settings of this rule.
- **Basis:** requirement, [W3C Trace Context](https://www.w3.org/TR/trace-context/)
- **Remarks:** own settings: format of a trace id (^\[0-9a-f\]{32}$), format of a span id (^\[0-9a-f\]{16}$); related: COR-005

### COR-005 Identifiers without a value

The identifier consists of zeros or is a word such as null or unknown.

- **Counts:** records. Records with an identifier
- **Why it matters:** Records of different requests seem to belong together, because they share the empty identifier.
- **Advice:** Leave the field out when there is no identifier, and find out why the context was empty.
- **Basis:** advice, [W3C Trace Context](https://www.w3.org/TR/trace-context/)
- **Remarks:** related: COR-004

### COR-006 Identifiers that are used for too long

One identifier occurs over a long period or in very many records.

- **Counts:** identifiers. Identifiers of operations
- **Why it matters:** Several operations are probably mixed under one identifier, so a search for one of them returns all.
- **Advice:** Create a new identifier for every request or message. A thread or connection that is used again often keeps the old one.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: longest period (24h), most records (10000); related: COR-005

### COR-007 Spans whose parent was not found

A span names a parent span that no loaded record belongs to.

- **Counts:** spans. Spans that name a parent, in operations that do not begin where the logs begin
- **Why it matters:** The trace falls into pieces. It is not visible who called this step.
- **Advice:** Load the logs of the calling service as well. If they are loaded, let it write at least one record per span, and pass the traceparent header on.
- **Basis:** advice, [W3C Trace Context](https://www.w3.org/TR/trace-context/)
- **Remarks:** interprets; related: COR-008

### COR-008 Operations with several trace IDs

Records with the same correlation ID have different trace IDs.

- **Counts:** operations. Operations with several records, a correlation ID and trace IDs
- **Why it matters:** Each trace shows only a part of the operation. The trace ID was probably not passed on between two services.
- **Advice:** Pass the traceparent header on with every call and with every message. Check proxies and queues that drop unknown headers.
- **Basis:** advice, [W3C Trace Context](https://www.w3.org/TR/trace-context/)
- **Remarks:** interprets; related: COR-007, COR-009

### COR-009 Services that share no identifier with others

None of the identifiers of the service occurs in the records of another service.

- **Counts:** services. Services that write identifiers, when there are at least two
- **Why it matters:** A request cannot be followed into or out of this service.
- **Advice:** Accept the identifier of the caller instead of creating a new one, and pass it on. A service that nobody calls is a harmless reason.
- **Basis:** advice, [W3C Trace Context](https://www.w3.org/TR/trace-context/)
- **Remarks:** interprets; related: COR-008

### COR-010 Messages without a message ID

The record names a queue or topic but not the ID of the message.

- **Counts:** records. Records about messages of a queue or topic that have another identifier. Those without any have their own rule
- **Why it matters:** A message that was delivered twice, late or never cannot be told from the others.
- **Advice:** Write the message ID when a message is published and when it is consumed.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)
- **Remarks:** related: COR-011

### COR-011 Causation ID is missing

The profile expects causation\_id, and the record does not have it.

- **Counts:** records. Records about messages. The profile must expect the field
- **Why it matters:** It is not visible which message caused this one, so a chain of events cannot be followed backwards.
- **Advice:** Copy the ID of the message that is being handled into every message that is published from there.
- **Basis:** recommendation of Log Detective
- **Remarks:** related: COR-001

### COR-012 Contradicting parents

A span names itself as its parent, or its records name different parents.

- **Counts:** spans. Spans that name a parent
- **Why it matters:** The order of the calls cannot be reconstructed.
- **Advice:** Take span and parent from the same activity, and do not store the parent in a field that lives longer than the span.
- **Basis:** advice, [OpenTelemetry Logs Data Model](https://opentelemetry.io/docs/specs/otel/logs/data-model/)

### COR-013 Services without any identifier

No record of the service contains an identifier of a trace, a request or a message.

- **Counts:** services. Services with enough records, except those whose records show that they belong to requests or messages: there every record is counted by its own rule
- **Why it matters:** Records can only be connected by their time. As soon as two requests run at once, this is guesswork.
- **Advice:** Introduce a trace or correlation ID and write it with every record of an operation.
- **Basis:** advice, [W3C Trace Context](https://www.w3.org/TR/trace-context/)
- **Remarks:** interprets; related: COR-001

## Errors and exceptions

| Rule | Finds | Severity | Weight | Tolerated | 0 points |
|---|---|---|---:|---:|---:|
| [ERR-001](#err-001-exceptions-without-a-message) | Exceptions without a message | Medium | 2 | 0 % | 100 % |
| [ERR-002](#err-002-exceptions-without-a-type) | Exceptions without a type | Medium | 2 | 0 % | 100 % |
| [ERR-003](#err-003-exceptions-without-a-stack-trace) | Exceptions without a stack trace | High | 3 | 0 % | 100 % |
| [ERR-004](#err-004-stack-traces-that-are-cut-off) | Stack traces that are cut off | Medium | 1 | 0 % | 50 % |
| [ERR-005](#err-005-missing-inner-exceptions) | Missing inner exceptions | Medium | 1 | 0 % | 100 % |
| [ERR-006](#err-006-the-same-exception-written-several-times) | The same exception written several times | Low | 1 | 5 % | 80 % |
| [ERR-007](#err-007-errors-without-an-identifier) | Errors without an identifier | High | 3 | 0 % | 100 % |
| [ERR-008](#err-008-error-messages-that-say-nothing) | Error messages that say nothing | Medium | 2 | 0 % | 50 % |
| [ERR-009](#err-009-errors-without-any-detail) | Errors without any detail | Medium | 2 | 0 % | 100 % |
| [ERR-010](#err-010-stack-traces-that-are-split-into-records) | Stack traces that are split into records | High | 2 | 0 % | 30 % |

### ERR-001 Exceptions without a message

The exception has a type or a stack trace, but no message.

- **Counts:** records. Records with an exception
- **Why it matters:** The type says what kind of problem it was, but not which file, which value or which address.
- **Advice:** Pass the exception object to the logging library, not only its type. Give your own exceptions a message with the values that matter.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)

### ERR-002 Exceptions without a type

The record has a stack trace or an exception message, but does not name the type of the exception.

- **Counts:** records. Records with a stack trace or a message of an exception
- **Why it matters:** Equal errors cannot be grouped, and alerts cannot be limited to one kind of error.
- **Advice:** Pass the exception object to the logging library instead of its message.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)

### ERR-003 Exceptions without a stack trace

The type of the exception is known, but not where it was thrown.

- **Counts:** records. Exceptions at level Error or above, or without a level
- **Why it matters:** The place in the code has to be guessed. Common exceptions can come from hundreds of places.
- **Advice:** Pass the exception object as its own argument. Writing only its message drops the stack trace.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)
- **Remarks:** related: ERR-004

### ERR-004 Stack traces that are cut off

The stack trace ends in the middle of a line or with an ellipsis.

- **Counts:** records. Records with a stack trace
- **Why it matters:** The inner exception, which is often the real cause, stands at the end and is missing.
- **Advice:** Raise the size limit of the transport or the collector, or shorten stack traces from the outside instead of from the end.
- **Basis:** recommendation of Log Detective
- **Remarks:** related: ERR-003

### ERR-005 Missing inner exceptions

The message says that the inner exception has the details, but the record does not contain one.

- **Counts:** records. Exceptions whose message refers to an inner exception
- **Why it matters:** The record says that the cause is known, but not what it is.
- **Advice:** Write the exception with all inner exceptions. In .NET this is what ToString() does.
- **Basis:** recommendation of Log Detective

### ERR-006 The same exception written several times

Within one operation the same exception is written again with another message, probably by the next layer.

- **Counts:** records. Exceptions with an identifier of an operation
- **Why it matters:** One failure looks like several. Error counts and alerts are too high, and reading takes longer.
- **Advice:** Write an exception where it is handled, and only there. Other layers pass it on or add their information to it.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets

### ERR-007 Errors without an identifier

The error does not say which request or message it belongs to.

- **Counts:** records. Errors and exceptions, except those of a starting or stopping application
- **Why it matters:** The records that led to the error cannot be found. This is the first thing that is needed after an incident.
- **Advice:** Make sure that error handlers run inside of the logging context of the request. Global handlers are often outside of it.
- **Basis:** advice, [W3C Trace Context](https://www.w3.org/TR/trace-context/)
- **Remarks:** related: COR-001

### ERR-008 Error messages that say nothing

The message is only a general sentence such as "Something went wrong".

- **Counts:** records. Errors
- **Why it matters:** The reader learns that something failed, which the level already said.
- **Advice:** Say what was attempted, with what, and why it failed: "Could not charge order {OrderId}: the payment service did not answer in {Timeout}".
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** own settings: general messages (a list); related: ERR-009, CTX-012

### ERR-009 Errors without any detail

The error contains no value in its message, no field of its own and no exception.

- **Counts:** records. Errors without an exception
- **Why it matters:** All records of this error look the same. It is not visible which customer, file or address was affected.
- **Advice:** Add the values that you would ask for first: the identifier of the affected object, the target of the call, the answer.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** interprets; related: ERR-008, ERR-007

### ERR-010 Stack traces that are split into records

A line of a stack trace is a record of its own instead of a part of the error before it.

- **Counts:** records. Exceptions, and lines of a stack trace that are records of their own
- **Why it matters:** The error and its stack trace are apart. Counts of records are far too high.
- **Advice:** Write one line per event (JSON does this), or configure the collector to join lines. If only Log Detective splits them, set the beginning of a record in a parser profile.
- **Basis:** recommendation of Log Detective

## Levels

| Rule | Finds | Severity | Weight | Tolerated | 0 points |
|---|---|---|---:|---:|---:|
| [SEV-001](#sev-001-records-without-a-level) | Records without a level | Medium | 3 | 0 % | 100 % |
| [SEV-002](#sev-002-unknown-levels) | Unknown levels | Medium | 2 | 0 % | 30 % |
| [SEV-003](#sev-003-different-names-for-one-level) | Different names for one level | Low | 1 | 0 % | 80 % |
| [SEV-004](#sev-004-many-debug-and-trace-records) | Many debug and trace records | Suggestion | 0.5 | 5 % | 70 % |
| [SEV-005](#sev-005-very-many-errors) | Very many errors | Suggestion | 0.5 | 10 % | 70 % |
| [SEV-006](#sev-006-exceptions-at-a-low-level) | Exceptions at a low level | Low | 2 | 0 % | 100 % |
| [SEV-007](#sev-007-one-message-at-different-levels) | One message at different levels | Suggestion | 0.5 | 2 % | 50 % |
| [SEV-008](#sev-008-share-of-errors-changes-strongly) | Share of errors changes strongly | Suggestion | 0.5 | 0 % | 100 % |

### SEV-001 Records without a level

The record has no level.

- **Counts:** records. Records that could be read
- **Why it matters:** Errors cannot be filtered or counted. An alert on errors does not see the record.
- **Advice:** Let the logging library write the level with every record.
- **Basis:** advice, [OpenTelemetry Logs Data Model](https://opentelemetry.io/docs/specs/otel/logs/data-model/)
- **Remarks:** related: SEV-002

### SEV-002 Unknown levels

The level is a word or a number whose meaning is not known.

- **Counts:** records. Records with a level
- **Why it matters:** The record is left out by every filter for a level.
- **Advice:** Use the usual names. If your system has its own, enter their meaning in the profile.
- **Basis:** advice, [OpenTelemetry Logs Data Model](https://opentelemetry.io/docs/specs/otel/logs/data-model/)
- **Remarks:** related: SEV-001

### SEV-003 Different names for one level

The same level is written in several ways, for example WARN, Warning and wrn.

- **Counts:** records. Records with a known level
- **Why it matters:** A search for one spelling misses the others. Log Detective knows the usual ones, other tools may not.
- **Advice:** Set one spelling in the output format of all services.
- **Basis:** advice, [OpenTelemetry Logs Data Model](https://opentelemetry.io/docs/specs/otel/logs/data-model/)

### SEV-004 Many debug and trace records

A large part of the records has the level Debug or Trace.

- **Counts:** records. Records with a level
- **Why it matters:** In production they cost storage and hide what matters. Debug records also contain confidential values more often.
- **Advice:** Set the lowest level to Information in production and lower it only for the part that you examine.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets

### SEV-005 Very many errors

A large part of the records has the level Error or Critical.

- **Counts:** records. Records with a level
- **Why it matters:** When everything is an error, nobody looks at errors any more. It can also be a real incident: then this finding says nothing about the logs.
- **Advice:** Use Error for what somebody has to act on. An expected refusal, such as a wrong password, is a warning or information.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets

### SEV-006 Exceptions at a low level

The record contains an exception, but its level is Information or lower.

- **Counts:** records. Records with an exception and a level
- **Why it matters:** Nobody who filters for errors or warnings sees the exception. If it was expected and handled, that is right.
- **Advice:** Review these places. Use at least Warning when the exception changed the result of an operation.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets

### SEV-007 One message at different levels

Records with the same message pattern have different levels.

- **Counts:** message patterns. Message patterns that occur often enough
- **Why it matters:** The level does not say how important the message is. Two places in the code probably judge the same event differently.
- **Advice:** Compare the places that write the message and agree on one level. A level that depends on the result can be intended.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets

### SEV-008 Share of errors changes strongly

The share of errors in the first half of the logs differs clearly from the second half.

- **Counts:** services. Services with enough records with a level
- **Why it matters:** Something changed: the application, its settings or its surroundings. Scores of the two halves are not comparable.
- **Advice:** Look at the time of the change. A new version or another lowest level are common reasons.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: smallest difference (5 percentage points), smallest factor (3)

## Security and privacy

| Rule | Finds | Severity | Weight | Tolerated | 0 points |
|---|---|---|---:|---:|---:|
| [SEC-001](#sec-001-passwords-in-the-logs) | Passwords in the logs | Critical | 2 | 0 % | 1 % |
| [SEC-002](#sec-002-api-keys-and-secret-keys-in-the-logs) | API keys and secret keys in the logs | Critical | 2 | 0 % | 1 % |
| [SEC-003](#sec-003-access-tokens-in-the-logs) | Access tokens in the logs | Critical | 2 | 0 % | 1 % |
| [SEC-004](#sec-004-refresh-tokens-in-the-logs) | Refresh tokens in the logs | Critical | 2 | 0 % | 1 % |
| [SEC-005](#sec-005-authorization-headers-in-the-logs) | Authorization headers in the logs | Critical | 2 | 0 % | 1 % |
| [SEC-006](#sec-006-json-web-tokens-in-the-logs) | JSON Web Tokens in the logs | Critical | 2 | 0 % | 1 % |
| [SEC-007](#sec-007-connection-strings-with-a-password-in-the-logs) | Connection strings with a password in the logs | Critical | 2 | 0 % | 1 % |
| [SEC-008](#sec-008-session-ids-and-cookies-in-the-logs) | Session IDs and cookies in the logs | High | 2 | 0 % | 1 % |
| [SEC-009](#sec-009-private-keys-in-the-logs) | Private keys in the logs | Critical | 2 | 0 % | 1 % |
| [SEC-010](#sec-010-secrets-in-urls-in-the-logs) | Secrets in URLs in the logs | Critical | 2 | 0 % | 1 % |
| [SEC-011](#sec-011-confidential-fields-of-the-application-in-the-logs) | Confidential fields of the application in the logs | Critical | 2 | 0 % | 1 % |
| [PII-001](#pii-001-e-mail-addresses-in-the-logs) | E-mail addresses in the logs | Medium | 1 | 0 % | 20 % |
| [PII-002](#pii-002-phone-numbers-in-the-logs) | Phone numbers in the logs | Medium | 1 | 0 % | 20 % |
| [PII-003](#pii-003-payment-card-numbers-in-the-logs) | Payment card numbers in the logs | Critical | 1 | 0 % | 1 % |
| [PII-004](#pii-004-personal-identifiers-in-the-logs) | Personal identifiers in the logs | Medium | 1 | 0 % | 20 % |

### SEC-001 Passwords in the logs

A value was found that looks like: password. It may be a false alarm; it was not tried out.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Everybody who can read the logs, their copies and their backups can use it. Logs are protected less than the systems they come from.
- **Advice:** Never write passwords, not even wrong ones: a typing error is close to the right one. Replace what was already written: treat it as known to others.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 50 once one record is affected; interprets

### SEC-002 API keys and secret keys in the logs

A value was found that looks like: api key or secret key. It may be a false alarm; it was not tried out.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Everybody who can read the logs, their copies and their backups can use it. Logs are protected less than the systems they come from.
- **Advice:** Write the name or the last four characters of a key if you need to know which one was used. Replace what was already written: treat it as known to others.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 50 once one record is affected; interprets

### SEC-003 Access tokens in the logs

A value was found that looks like: access token. It may be a false alarm; it was not tried out.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Everybody who can read the logs, their copies and their backups can use it. Logs are protected less than the systems they come from.
- **Advice:** Remove headers and bodies that contain tokens before they are written. Write the subject or the client ID instead. Replace what was already written: treat it as known to others.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 50 once one record is affected; interprets

### SEC-004 Refresh tokens in the logs

A value was found that looks like: refresh token. It may be a false alarm; it was not tried out.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Everybody who can read the logs, their copies and their backups can use it. Logs are protected less than the systems they come from.
- **Advice:** Remove answers of the token endpoint from the logs. A refresh token is valid for a long time. Replace what was already written: treat it as known to others.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 50 once one record is affected; interprets

### SEC-005 Authorization headers in the logs

A value was found that looks like: authorization header. It may be a false alarm; it was not tried out.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Everybody who can read the logs, their copies and their backups can use it. Logs are protected less than the systems they come from.
- **Advice:** Exclude the header Authorization in the logging of requests. Most libraries have a list of headers to hide. Replace what was already written: treat it as known to others.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 50 once one record is affected; interprets

### SEC-006 JSON Web Tokens in the logs

A value was found that looks like: json web token. It may be a false alarm; it was not tried out.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Everybody who can read the logs, their copies and their backups can use it. Logs are protected less than the systems they come from.
- **Advice:** Write single claims that you need, not the token. Its content can be read by everybody, and its signature gives access. Replace what was already written: treat it as known to others.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 50 once one record is affected; interprets

### SEC-007 Connection strings with a password in the logs

A value was found that looks like: connection string with a password. It may be a false alarm; it was not tried out.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Everybody who can read the logs, their copies and their backups can use it. Logs are protected less than the systems they come from.
- **Advice:** Write only server and database. Use a login without a password where the platform offers it. Replace what was already written: treat it as known to others.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 50 once one record is affected; interprets

### SEC-008 Session IDs and cookies in the logs

A value was found that looks like: session id or cookie. It may be a false alarm; it was not tried out.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Everybody who can read the logs, their copies and their backups can use it. Logs are protected less than the systems they come from.
- **Advice:** Write a hash of the session ID when you need to follow a session. Replace what was already written: treat it as known to others.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 50 once one record is affected; interprets

### SEC-009 Private keys in the logs

A value was found that looks like: private key. It may be a false alarm; it was not tried out.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Everybody who can read the logs, their copies and their backups can use it. Logs are protected less than the systems they come from.
- **Advice:** Remove the output at once and replace the key pair. Replace what was already written: treat it as known to others.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 50 once one record is affected; interprets

### SEC-010 Secrets in URLs in the logs

A value was found that looks like: secret in a url. It may be a false alarm; it was not tried out.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Everybody who can read the logs, their copies and their backups can use it. Logs are protected less than the systems they come from.
- **Advice:** Send secrets in a header or in the body. URLs are also written by proxies, browsers and web servers. Replace what was already written: treat it as known to others.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 50 once one record is affected; interprets

### SEC-011 Confidential fields of the application in the logs

A value was found that looks like: confidential field of the application. It may be a false alarm; it was not tried out.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Everybody who can read the logs, their copies and their backups can use it. Logs are protected less than the systems they come from.
- **Advice:** Hide the field in the logging library. The names and patterns come from your profile. Replace what was already written: treat it as known to others.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 50 once one record is affected; interprets

### PII-001 E-mail addresses in the logs

A value was found that looks like: e-mail address. It can identify a person.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Personal data in logs falls under the same duties as in a database: a purpose, a period and deletion. This check does not say whether you fulfil them.
- **Advice:** Write an internal user ID instead of the address.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 90 once one record is affected; interprets

### PII-002 Phone numbers in the logs

A value was found that looks like: phone number. It can identify a person.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Personal data in logs falls under the same duties as in a database: a purpose, a period and deletion. This check does not say whether you fulfil them.
- **Advice:** Write an internal ID, or only the last digits.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 90 once one record is affected; interprets

### PII-003 Payment card numbers in the logs

A value was found that looks like: payment card number. It can identify a person.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Personal data in logs falls under the same duties as in a database: a purpose, a period and deletion. This check does not say whether you fulfil them.
- **Advice:** Write at most the last four digits. The rules of the card industry forbid more in logs.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 50 once one record is affected; interprets

### PII-004 Personal identifiers in the logs

A value was found that looks like: personal identifier. It can identify a person.

- **Counts:** records. All records, including damaged ones
- **Why it matters:** Personal data in logs falls under the same duties as in a database: a purpose, a period and deletion. This check does not say whether you fulfil them.
- **Advice:** Write an internal ID that means nothing outside of your system.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** scores at most 90 once one record is affected; interprets

## Volume and noise

| Rule | Finds | Severity | Weight | Tolerated | 0 points |
|---|---|---|---:|---:|---:|
| [NOI-001](#noi-001-records-that-exist-twice) | Records that exist twice | Medium | 2 | 0 % | 30 % |
| [NOI-002](#noi-002-the-same-message-many-times-in-a-row) | The same message many times in a row | Low | 2 | 2 % | 50 % |
| [NOI-003](#noi-003-a-few-messages-make-up-most-of-the-logs) | A few messages make up most of the logs | Suggestion | 0.5 | 0 % | 70 % |
| [NOI-004](#noi-004-log-storms) | Log storms | Medium | 1 | 1 % | 50 % |
| [NOI-005](#noi-005-many-records-about-retries) | Many records about retries | Low | 1 | 2 % | 40 % |
| [NOI-006](#noi-006-health-checks-in-the-logs) | Health checks in the logs | Low | 1 | 1 % | 40 % |
| [NOI-007](#noi-007-very-large-records) | Very large records | Medium | 1 | 0 % | 20 % |
| [NOI-008](#noi-008-contents-of-requests-in-the-logs) | Contents of requests in the logs | Medium | 1 | 1 % | 50 % |
| [NOI-009](#noi-009-very-large-stack-traces) | Very large stack traces | Low | 1 | 0 % | 50 % |
| [NOI-010](#noi-010-frequent-messages-without-information) | Frequent messages without information | Suggestion | 0.5 | 5 % | 70 % |

### NOI-001 Records that exist twice

The record is equal to an earlier one of the same source in every character, its time included. The last 200,000 records are compared.

- **Counts:** records. Records with a time and an original text
- **Why it matters:** Counts, rates and alerts are too high, and the storage is paid twice.
- **Advice:** Look for two outputs that write to the same file, for a logger that passes records to its parent as well, and for a collector that reads a file again.
- **Basis:** recommendation of Log Detective

### NOI-002 The same message many times in a row

A service writes the same message pattern again and again, with nothing in between.

- **Counts:** records. Records with a time
- **Why it matters:** Everything else scrolls out of sight. The hundredth line says no more than the first.
- **Advice:** Write a summary with a count, for example "250 items imported in {Duration}", or write only every n-th record.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: longest series (20), longest pause in a series (1s); related: NOI-004

### NOI-003 A few messages make up most of the logs

One message pattern has a very large share of all records.

- **Counts:** records. All records with a message pattern
- **Why it matters:** The volume is decided by one line of code. Changing it saves more than everything else.
- **Advice:** Check who reads this message. Often a metric answers the question better and costs almost nothing.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: largest share of one pattern (25 %); related: NOI-010

### NOI-004 Log storms

Within one minute a message pattern is written far more often than usual and more often than the setting.

- **Counts:** records. Records with a time and a message pattern
- **Why it matters:** A storm fills disks and budgets, slows the application down and hides the first error, which started it.
- **Advice:** Limit how often one message may be written per minute, and wait longer between attempts of a failing operation.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: records per minute (1000), times the usual rate (10); related: NOI-002, NOI-005

### NOI-005 Many records about retries

A noticeable part of the records reports another attempt.

- **Counts:** records. Records that could be read
- **Why it matters:** Every attempt is written, but the reader wants to know whether it worked in the end. Many retries also point to a real problem.
- **Advice:** Write the first failure and the final result with the number of attempts. Write single attempts at the level Debug.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; related: RDY-006

### NOI-006 Health checks in the logs

A noticeable part of the records comes from calls that only ask whether the service is alive.

- **Counts:** records. Records that could be read
- **Why it matters:** They repeat every few seconds for ever and say nothing as long as they succeed.
- **Advice:** Exclude the addresses of health checks from the logging of requests, and write only failures.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets

### NOI-007 Very large records

The record is larger than the setting.

- **Counts:** records. All records. Large stack traces, contents of requests and long messages have their own rules
- **Why it matters:** Transports and stores cut or reject large records. Reading and searching become slow.
- **Advice:** Write the identifier of an object instead of the whole object.
- **Basis:** recommendation of Log Detective
- **Remarks:** own settings: largest size (16 KB); related: NOI-008, NOI-009, CTX-017

### NOI-008 Contents of requests in the logs

The record contains the body of a request, an answer or a message.

- **Counts:** records. Records about requests and messages
- **Why it matters:** Bodies are large and are the most common way for confidential values to get into logs.
- **Advice:** Write size, type and the identifiers from the body. Keep whole bodies only for a short examination.
- **Basis:** advice, [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html)
- **Remarks:** interprets; related: NOI-007

### NOI-009 Very large stack traces

The stack trace is larger than the setting.

- **Counts:** records. Records with a stack trace
- **Why it matters:** Large stack traces are cut by transports, and most of their lines belong to frameworks.
- **Advice:** Let the logging library shorten frames of frameworks. Keep the frames of your code and all inner exceptions.
- **Basis:** recommendation of Log Detective
- **Remarks:** own settings: largest size (16 KB); related: NOI-007

### NOI-010 Frequent messages without information

A frequent message is always the same: no value in it and no field of its own.

- **Counts:** records. All records with a message pattern
- **Why it matters:** Thousands of equal lines cost as much as useful ones, and a counter would say the same.
- **Advice:** Add the value that differs, or replace the message by a metric.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: share that makes a pattern frequent (1 %); related: NOI-003

## Messages and context

| Rule | Finds | Severity | Weight | Tolerated | 0 points |
|---|---|---|---:|---:|---:|
| [CTX-001](#ctx-001-service-name-is-missing) | Service name is missing | High | 3 | 0 % | 100 % |
| [CTX-002](#ctx-002-environment-is-missing) | Environment is missing | Medium | 1 | 0 % | 100 % |
| [CTX-003](#ctx-003-version-of-the-application-is-missing) | Version of the application is missing | Medium | 1 | 0 % | 100 % |
| [CTX-004](#ctx-004-host-name-is-missing) | Host name is missing | Low | 1 | 0 % | 100 % |
| [CTX-005](#ctx-005-container-or-pod-is-missing) | Container or pod is missing | Low | 1 | 0 % | 100 % |
| [CTX-006](#ctx-006-name-of-the-operation-is-missing) | Name of the operation is missing | Medium | 2 | 0 % | 100 % |
| [CTX-007](#ctx-007-event-id-is-missing) | Event ID is missing | Low | 1 | 0 % | 100 % |
| [CTX-008](#ctx-008-endpoint-is-missing) | Endpoint is missing | Medium | 2 | 0 % | 100 % |
| [CTX-009](#ctx-009-http-method-is-missing) | HTTP method is missing | Low | 1 | 0 % | 100 % |
| [CTX-010](#ctx-010-http-status-is-missing) | HTTP status is missing | Medium | 2 | 0 % | 100 % |
| [CTX-011](#ctx-011-empty-messages) | Empty messages | Medium | 2 | 0 % | 30 % |
| [CTX-012](#ctx-012-messages-that-say-nothing) | Messages that say nothing | Low | 1 | 1 % | 40 % |
| [CTX-013](#ctx-013-placeholders-that-were-not-filled-in) | Placeholders that were not filled in | Medium | 2 | 0 % | 20 % |
| [CTX-014](#ctx-014-values-that-were-not-turned-into-text) | Values that were not turned into text | Low | 1 | 0 % | 30 % |
| [CTX-015](#ctx-015-durations-without-a-unit) | Durations without a unit | Medium | 1 | 0 % | 100 % |
| [CTX-016](#ctx-016-messages-that-are-cut-off) | Messages that are cut off | Low | 1 | 0 % | 30 % |
| [CTX-017](#ctx-017-very-long-messages) | Very long messages | Low | 1 | 0 % | 30 % |
| [CTX-018](#ctx-018-one-event-id-for-different-events) | One event ID for different events | Low | 1 | 0 % | 60 % |
| [CTX-019](#ctx-019-messages-without-a-stable-pattern) | Messages without a stable pattern | Low | 1 | 5 % | 60 % |

### CTX-001 Service name is missing

The profile expects service, and the record does not have it under any known name.

- **Counts:** records. Records that could be read. The profile must expect the field
- **Why it matters:** Records of several applications cannot be told apart once they are in one place.
- **Advice:** Set the name of the service once in the configuration of the logging library or of the collector.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)

### CTX-002 Environment is missing

The profile expects environment, and the record does not have it under any known name.

- **Counts:** records. Records that could be read. The profile must expect the field
- **Why it matters:** A record of a test system can be taken for one of production.
- **Advice:** Write the environment as a field of every record.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)

### CTX-003 Version of the application is missing

The profile expects version, and the record does not have it under any known name.

- **Counts:** records. Records that could be read. The profile must expect the field
- **Why it matters:** It cannot be seen whether an error came with a new version.
- **Advice:** Write the version of the build as a field of every record.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)

### CTX-004 Host name is missing

The profile expects host, and the record does not have it under any known name.

- **Counts:** records. Records that could be read. The profile must expect the field
- **Why it matters:** A problem of a single machine looks like a problem of the service.
- **Advice:** Let the logging library or the collector add the name of the host.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)

### CTX-005 Container or pod is missing

The profile expects container, and the record does not have it under any known name.

- **Counts:** records. Records that could be read. The profile must expect the field
- **Why it matters:** The instance that wrote the record cannot be found in the orchestrator.
- **Advice:** Let the collector add the metadata of the container.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)

### CTX-006 Name of the operation is missing

The profile expects operation, and the record does not have it under any known name.

- **Counts:** records. Records of an operation. The profile must expect the field
- **Why it matters:** Records cannot be grouped by what the application was doing.
- **Advice:** Write a fixed name for the use case, the job or the handler, without values in it.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)

### CTX-007 Event ID is missing

The profile expects event\_id, and the record does not have it under any known name.

- **Counts:** records. Records that could be read. The profile must expect the field
- **Why it matters:** An event can only be found through the wording of its message, which changes.
- **Advice:** Give events that you search for or alert on a fixed ID or name.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)

### CTX-008 Endpoint is missing

The profile expects endpoint, and the record does not have it under any known name.

- **Counts:** records. Records about HTTP requests. The profile must expect the field
- **Why it matters:** It is not visible which address was called.
- **Advice:** Write the route, best with placeholders for values: /orders/{id}.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)

### CTX-009 HTTP method is missing

The profile expects http\_method, and the record does not have it under any known name.

- **Counts:** records. Records about HTTP requests. The profile must expect the field
- **Why it matters:** Reading and changing the same address cannot be told apart.
- **Advice:** Write the method next to the route.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)

### CTX-010 HTTP status is missing

The profile expects http\_status, and the record does not have it under any known name.

- **Counts:** records. Records about the end of an HTTP request. The profile must expect the field
- **Why it matters:** The record says that a request ended, but not how.
- **Advice:** Write the status code as a number in its own field.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)

### CTX-011 Empty messages

The record has no message.

- **Counts:** records. Records that could be read
- **Why it matters:** Only the fields tell what happened, and only somebody who knows them understands it.
- **Advice:** Write a short sentence with every event, even when all values are in fields.
- **Basis:** advice, [OpenTelemetry Logs Data Model](https://opentelemetry.io/docs/specs/otel/logs/data-model/)

### CTX-012 Messages that say nothing

The whole message is a word such as "done", "ok" or "here".

- **Counts:** records. Records below the level Error
- **Why it matters:** Nobody but its author knows what was done, and in half a year not even the author.
- **Advice:** Say what was done and to what: "Imported {Count} orders from {File}".
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: messages without content (a list); related: ERR-008

### CTX-013 Placeholders that were not filled in

The message contains a placeholder such as {OrderId}, %s or ${name} instead of its value.

- **Counts:** records. Records with a message
- **Why it matters:** The one value that the message was written for is missing.
- **Advice:** Compare the number of placeholders with the number of values. Some libraries need another syntax: {} for SLF4J, %s for Python, {Name} for .NET.
- **Basis:** recommendation of Log Detective
- **Remarks:** own settings: placeholder (a list)

### CTX-014 Values that were not turned into text

The message contains null, undefined, or the name of a type instead of a value.

- **Counts:** records. Records with a message
- **Why it matters:** The author expected a value here. It is not visible whether it was missing or only not written.
- **Advice:** Write the properties of an object, not the object. Say "no customer" when there is none.
- **Basis:** recommendation of Log Detective
- **Remarks:** own settings: value without content (a list); related: CTX-013

### CTX-015 Durations without a unit

The duration is a plain number, and its name does not say the unit.

- **Counts:** records. Records with a duration
- **Why it matters:** 35 can be milliseconds or seconds. Log Detective does not guess, so the record has no duration in waterfalls and statistics.
- **Advice:** Put the unit into the name: duration\_ms. The conventions of OpenTelemetry use seconds.
- **Basis:** advice, [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/)
- **Remarks:** related: RDY-004

### CTX-016 Messages that are cut off

A long message ends with an ellipsis or with a note that it was shortened.

- **Counts:** records. Records with a message
- **Why it matters:** The missing part is lost, and nobody knows how much it was.
- **Advice:** Raise the limit, or put long contents into a field that you shorten on purpose and with a note.
- **Basis:** recommendation of Log Detective
- **Remarks:** related: CTX-017

### CTX-017 Very long messages

The first line of the message is longer than the setting.

- **Counts:** records. Records with a message
- **Why it matters:** Nobody reads it, and the important part is hard to find.
- **Advice:** Write one sentence and put the rest into fields.
- **Basis:** recommendation of Log Detective
- **Remarks:** own settings: longest message (2000 characters); related: NOI-007, CTX-016

### CTX-018 One event ID for different events

Many different messages share one event ID.

- **Counts:** event IDs. Event IDs
- **Why it matters:** The ID cannot be used to find or count an event.
- **Advice:** Give every kind of event its own ID. The value 0 usually means that none was set.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: most message patterns per event id (3); related: CTX-007

### CTX-019 Messages without a stable pattern

Very many messages have a wording of their own, so they fit no pattern.

- **Counts:** records. All records with a message pattern, when there are enough
- **Why it matters:** Equal events cannot be counted, and rare messages do not stand out.
- **Advice:** Keep the wording of a message constant and pass what differs as values.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; related: STR-016

## Investigation readiness

| Rule | Finds | Severity | Weight | Tolerated | 0 points |
|---|---|---|---:|---:|---:|
| [RDY-001](#rdy-001-operations-whose-end-was-not-observed) | Operations whose end was not observed | High | 3 | 2 % | 60 % |
| [RDY-002](#rdy-002-operations-whose-beginning-was-not-observed) | Operations whose beginning was not observed | Low | 1 | 10 % | 90 % |
| [RDY-003](#rdy-003-errors-without-a-consequence) | Errors without a consequence | Medium | 2 | 0 % | 60 % |
| [RDY-004](#rdy-004-ends-without-a-duration) | Ends without a duration | Medium | 2 | 0 % | 100 % |
| [RDY-005](#rdy-005-requests-without-an-answer) | Requests without an answer | Medium | 2 | 2 % | 60 % |
| [RDY-006](#rdy-006-retries-without-a-result) | Retries without a result | Medium | 1 | 0 % | 60 % |
| [RDY-007](#rdy-007-operations-with-a-single-record) | Operations with a single record | Suggestion | 0.5 | 30 % | 100 % |
| [RDY-008](#rdy-008-gaps-in-the-logs) | Gaps in the logs | Low | 1 | 0 % | 100 % |
| [RDY-009](#rdy-009-expected-steps-that-were-not-observed) | Expected steps that were not observed | Medium | 2 | 0 % | 60 % |

### RDY-001 Operations whose end was not observed

A record says that the operation began. No later record says how it ended.

- **Counts:** operations. Operations with a record about their beginning that do not reach the end of the logs
- **Why it matters:** It is not visible whether the operation succeeded, failed or still runs. A crash looks the same as forgotten logging.
- **Advice:** Write exactly one record at the end of every operation, also when it fails, with the result and the duration.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; related: RDY-003

### RDY-002 Operations whose beginning was not observed

A record says that the operation ended. No earlier record says that it began.

- **Counts:** operations. Operations with a record about their end that do not begin where the logs begin
- **Why it matters:** Waiting time and duration are unknown, unless the last record states them.
- **Advice:** Write a record when an operation begins, or write its duration at the end.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; related: RDY-004

### RDY-003 Errors without a consequence

The operation contains an error, but no record says whether the operation failed because of it or went on.

- **Counts:** operations. Operations with an error that do not reach the end of the logs
- **Why it matters:** The most important question after an error stays open: what did the customer notice?
- **Advice:** Write the result of the operation where it is decided, for example "Order {OrderId} was rejected" or "used the cached price".
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; related: RDY-001

### RDY-004 Ends without a duration

The record reports that something was completed, but not how long it took.

- **Counts:** records. Records of an operation that report its end
- **Why it matters:** Slow operations cannot be found without calculating the time from two records, which needs an identifier and both of them.
- **Advice:** Measure the time in the application and write it with the unit in the name of the field.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; related: CTX-015, RDY-002

### RDY-005 Requests without an answer

The operation contains an HTTP request, but no record with a status.

- **Counts:** operations. Operations with an HTTP request that do not reach the end of the logs
- **Why it matters:** It is not visible whether the request was answered.
- **Advice:** Write the status when the request ends, also when it was aborted.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; related: RDY-001, CTX-010

### RDY-006 Retries without a result

The last thing that is known about the operation is another attempt.

- **Counts:** operations. Operations with a retry that do not reach the end of the logs
- **Why it matters:** It is not visible whether the attempt worked or the operation was given up.
- **Advice:** Write the final result with the number of attempts.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; related: NOI-005, RDY-001

### RDY-007 Operations with a single record

The identifier of the operation occurs only once.

- **Counts:** identifiers. Identifiers of operations
- **Why it matters:** There is nothing to follow. The other records may lack the identifier, or the operation writes only one record, which can be intended.
- **Advice:** Check whether all records of a request get the identifier. One complete record at the end of a request is a good practice as well.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; related: COR-001

### RDY-008 Gaps in the logs

A service writes regularly and then nothing at all for a long time.

- **Counts:** services. Services with enough records with a time
- **Why it matters:** It is not visible whether nothing happened or records were lost. A stopped service, a lost file or a full disk look the same.
- **Advice:** Compare the period with deployments and with the rotation of the files. A regular record that says "alive" makes gaps clear.
- **Basis:** recommendation of Log Detective
- **Remarks:** interprets; own settings: shortest gap (10m), times the usual pause (20)

### RDY-009 Expected steps that were not observed

A saved pattern describes the steps of a process, and one of them was not found in time.

- **Counts:** sequences. Sequences of the patterns that are saved in the workspace
- **Why it matters:** Either the step did not happen, or it is not logged. The logs alone cannot tell.
- **Advice:** Open the pattern to see where the sequences stop. If the step did happen, let it write a record.
- **Basis:** recommendation of Log Detective

## Profiles

The weights of the categories. Only their proportions matter.

| Profile | Timestamps | Structure and schema | Correlation | Errors and exceptions | Levels | Security and privacy | Volume and noise | Messages and context | Investigation readiness |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| General Purpose | 10 | 15 | 15 | 10 | 5 | 15 | 10 | 10 | 10 |
| Production Applications | 10 | 12 | 15 | 15 | 5 | 18 | 10 | 8 | 7 |
| Development Environment | 10 | 20 | 10 | 20 | 5 | 15 | 5 | 10 | 5 |
| Distributed Microservices | 12 | 13 | 25 | 10 | 3 | 13 | 6 | 8 | 10 |
| Legacy Applications | 20 | 5 | 5 | 20 | 10 | 20 | 10 | 10 | 0 |
| HTTP/API Services | 8 | 13 | 17 | 12 | 4 | 18 | 8 | 12 | 8 |
| Background Workers | 10 | 13 | 12 | 15 | 5 | 12 | 10 | 8 | 15 |
| Event-Driven Systems | 12 | 12 | 23 | 10 | 3 | 13 | 7 | 7 | 13 |
| OpenTelemetry-Oriented | 10 | 18 | 25 | 10 | 5 | 12 | 5 | 10 | 5 |
| Security and Privacy Review | 0 | 0 | 0 | 0 | 0 | 85 | 15 | 0 | 0 |

### General Purpose

For any application. Expects a service name and leaves everything else to what the logs show.

- **Expected fields:** `service`
- **Smallest number of records:** 20

### Production Applications

For systems in operation. Asks for what is needed after an incident at night, and is strict about confidential values and volume.

- **Expected fields:** `service`, `environment`, `version`, `host`
- **Smallest number of records:** 20
- **SEV-004**, many debug and trace records: weight 1, tolerated 1 %, 0 points from 30 %
- **ERR-003**, exceptions without a stack trace: weight 4
- **ERR-007**, errors without an identifier: weight 4
- **NOI-006**, health checks in the logs: 0 points from 20 %

### Development Environment

For logs from a developer machine or a test system. Debug records and stack traces are welcome, volume does not matter much.

- **Expected fields:** none
- **Smallest number of records:** 10
- **Switched off:** SEV-004, SEV-005, SEV-008, NOI-009, RDY-008, TIME-012
- **TIME-003**, times without a time zone: weight 1, tolerated 20 %
- **NOI-002**, the same message many times in a row: longest series 100

### Distributed Microservices

For many services that work on one request together. Correlation decides whether such logs can be used.

- **Expected fields:** `service`, `environment`, `version`, `trace_id`, `span_id`, `operation`
- **Smallest number of records:** 20
- **COR-001**, records without an identifier: weight 4
- **COR-009**, services that share no identifier with others: weight 3
- **TIME-011**, clocks that do not agree: weight 3, smallest difference 50ms

### Legacy Applications

For older applications that write plain text and cannot be changed much. Judges what is possible there: readable times, levels and errors.

- **Expected fields:** none
- **Smallest number of records:** 20
- **Switched off:** STR-001, STR-016, STR-015, COR-004, COR-009, COR-013, CTX-019, NOI-010
- **TIME-003**, times without a time zone: weight 1, tolerated 50 %
- **TIME-007**, times that are not precise enough: required precision 1s
- **COR-001**, records without an identifier: weight 1, tolerated 50 %
- **ERR-007**, errors without an identifier: weight 1, tolerated 50 %

### HTTP/API Services

For web applications and interfaces. Every request should be found with its route, method, status, duration and identifier.

- **Expected fields:** `service`, `environment`, `version`, `trace_id`, `endpoint`, `http_method`, `http_status`
- **Smallest number of records:** 20
- **RDY-004**, ends without a duration: weight 3
- **RDY-005**, requests without an answer: weight 3
- **NOI-006**, health checks in the logs: weight 2

### Background Workers

For jobs, schedules and services without a user in front. Nobody notices when they fail silently, so beginning, end and result count most.

- **Expected fields:** `service`, `version`, `host`, `operation`
- **Smallest number of records:** 20
- **Switched off:** RDY-005
- **RDY-001**, operations whose end was not observed: weight 4
- **RDY-008**, gaps in the logs: weight 2, shortest gap 1h
- **COR-006**, identifiers that are used for too long: longest period 72h, most records 100000

### Event-Driven Systems

For producers and consumers of message brokers such as Kafka and RabbitMQ. Asks for message and causation IDs, and accepts redeliveries.

- **Expected fields:** `service`, `version`, `trace_id`, `operation`, `message_id`, `causation_id`
- **Smallest number of records:** 20
- **COR-010**, messages without a message ID: weight 4
- **COR-011**, causation ID is missing: weight 2
- **RDY-006**, retries without a result: weight 3
- **NOI-005**, many records about retries: tolerated 5 %
- **COR-006**, identifiers that are used for too long: longest period 168h

### OpenTelemetry-Oriented

For logs that follow the data model and the conventions of OpenTelemetry: trace and span IDs in their exact format, resource attributes and known levels.

- **Expected fields:** `service`, `environment`, `version`, `trace_id`, `span_id`
- **Smallest number of records:** 20
- **COR-004**, trace IDs in another format: weight 3
- **COR-007**, spans whose parent was not found: weight 2
- **STR-003**, one piece of information under several names: weight 3
- **SEV-002**, unknown levels: weight 3

### Security and Privacy Review

Only looks for confidential and personal values and for what leads to them. The score says nothing about the usefulness of the logs, and it is no proof of compliance.

- **Expected fields:** none
- **Smallest number of records:** 20
- **Switched off:** NOI-001, NOI-002, NOI-003, NOI-004, NOI-005, NOI-006, NOI-007, NOI-009, NOI-010
- **PII-001**, e-mail addresses in the logs: weight 2, 0 points from 5 %
- **PII-002**, phone numbers in the logs: weight 2, 0 points from 5 %
- **PII-003**, payment card numbers in the logs: weight 3
- **PII-004**, personal identifiers in the logs: weight 2, 0 points from 5 %
- **NOI-008**, contents of requests in the logs: tolerated 0 %, 0 points from 20 %
