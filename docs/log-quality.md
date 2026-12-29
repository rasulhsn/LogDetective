# Log quality

**Log Quality** (`Ctrl+Q`) answers a question that you usually ask too late: *will these logs be enough when something goes
wrong?* It checks how well the logs are written, not how well the system runs. 112 rules look at times, structure,
identifiers, errors, levels, confidential values, volume and context. Every point that is missing can be followed to the records
behind it.

The score is a heuristic for improving logs. It is no certification and no proof that a law or a standard is fulfilled.

- [Use it](#use-it)
- [What is analyzed](#what-is-analyzed)
- [How the score is calculated](#how-the-score-is-calculated)
- [When a rule does not count](#when-a-rule-does-not-count)
- [Rules and where they come from](#rules-and-where-they-come-from)
- [Profiles](#profiles)
- [Confidential values](#confidential-values)
- [Volume and cost](#volume-and-cost)
- [Save, compare, report](#save-compare-report)
- [Speed and memory](#speed-and-memory)
- [Limits](#limits)

![Overview of the log quality](assets/screenshots/log-quality.png)

## Use it

1. Tick your sources in the side panel and open **Log Quality**.
2. Choose a [profile](#profiles) that fits your system, for example *HTTP/API Services*.
3. Press **Analyze** or `F5`. The first results appear while the rest is still being read.
4. On **Overview**, start with the category that loses the most points. A click leads to its findings.
5. Select a finding. It says what was found, why it matters, how to improve it, and shows masked examples.
   **Open records** shows the original records in the Log Explorer.
6. Change the logging, collect new logs, analyze them, and [compare](#save-compare-report) both results.

| Section | Shows |
|---|---|
| **Overview** | Score, grade, coverage, categories and what to improve first |
| **Findings** | Every rule that found something, with filters and the evidence |
| **Categories** | All rules of a category, also those that passed or could not be checked |
| **Services** | A heatmap of services and categories: which team can improve what |
| **Schema Explorer** | Every field with its types, how often it is present, and names that mean the same |
| **Security & Privacy** | Confidential and personal values, always masked |
| **Volume & Noise** | The messages that take the most space, and what they cost |
| **Recommendations** | Findings in the order of their effect, with code examples for .NET, Serilog, NLog, SLF4J, Python and OpenTelemetry |
| **Compare** | Two results, sources, periods, services or versions |
| **Profiles & Settings** | What good logs mean for your system |

The code examples are recommendations. Log Detective sees only the records, not the source code that wrote them.

![A finding with its evidence](assets/screenshots/log-quality-findings.png)

## What is analyzed

| Choice | Meaning |
|---|---|
| **Selected sources**, **All sources** | The sources are read directly, without the limit of the Log Explorer |
| **Loaded records** | What the Log Explorer shows now, with its filters |
| Records of another page | **Log quality** in the Log Explorer (all or the selected records) and on the Query page passes them on |
| **Live tail** | The last 200 records of each selected source and every new one, with the filters of the Log Explorer |

**Service**, **Version** and **Period** narrow the choice further. A loaded result with filters is a biased sample: if you
searched for errors only, all rules see only errors.

| Way of reading | Use it when |
|---|---|
| **Quick scan** | you want a first impression. It reads the first 20,000 records of each source; you can change the number |
| **Full analysis** | you want exact numbers |
| **Sample** | the logs are very large. Every record is read, but only a share of the *operations* is analyzed, 10 % by default |

A sample takes all records of an operation or none, so its rules still see complete requests. The choice depends only on the
identifiers: the same logs give the same sample in every run.

Every result names its limits above the page, for example a source that failed or a sample. A partial result is never shown as a
complete one.

## How the score is calculated

The same records and the same profile always give the same score. Nothing is learned, guessed or sent away.

**1. Share.** A rule counts the records that it is about and how many of them are affected. Records it is not about do not
count: a missing stack trace is only a problem for errors.

**2. Rule.** Each rule has a *tolerated* share that costs nothing and a *limit* from which on it scores 0. Between them the score
falls evenly:

    rule score = 100 × (1 − (share − tolerated) / (limit − tolerated)),   between 0 and 100

Rules about confidential values also have a best possible score as soon as one record is affected, because one password is
already too many.

**3. Category.** The average of its rules, weighted by the weight of each rule. A suggestion weighs half as much as other rules
unless the rule says otherwise. **A critical finding limits its category to 50 points.**

**4. Overall.** The average of the categories, weighted by the profile. These are the standard weights:

| Category | Weight |
|---|---:|
| Timestamps | 10 |
| Structure and schema | 15 |
| Correlation | 15 |
| Errors and exceptions | 10 |
| Levels | 5 |
| Security and privacy | 15 |
| Volume and noise | 10 |
| Messages and context | 10 |
| Investigation readiness | 10 |

| Grade | Score |
|---|---|
| A | from 90 |
| B | from 80 |
| C | from 70 |
| D | from 60 |
| F | below 60 |

**A critical finding limits the grade to C**, whatever the score is.

*Example.* 4 % of the errors have no exception. A rule tolerates 1 % and scores 0 from 21 % on: 100 × (1 − 3/20) = **85**. If the
rule has weight 2 in a category whose other rules have weight 8 and score 100, the category has (2 × 85 + 8 × 100) / 10 = **97**. With
a weight of 10 of 100 for that category, the finding costs **0.3 points** overall.

The points in the lists are calculated in the same way, so the losses of all findings add up to what is missing to 100.

### Coverage and confidence

**Coverage** is the weighted share of the applicable checks that could be carried out and scored. **Confidence** says how
directly a rule sees the problem: *high* for facts such as a missing time, lower for rules that interpret text, for few
records and for estimated numbers.

## When a rule does not count

| State | Meaning | Effect on the score |
|---|---|---|
| Passed, Finding | The rule was checked | Counts |
| Does not apply | There are no records of its kind, for example no HTTP requests | None |
| Could not be checked | Records exist but lack what the rule needs | None, but lowers the coverage |
| Too few records | Fewer than the profile asks for, 20 by default | None; a finding is still shown |
| Switched off | By the profile | None |

The weights of the remaining rules and categories are scaled up to 100 %, so nothing is judged that was not seen. There is **no
overall score** but *Insufficient data*, with the reason, when

- fewer records were analyzed than the profile asks for,
- the format of more than half of the records was not understood,
- fewer than five rules could be scored, or
- the coverage is below 40 %.

One defect costs points once. When several rules describe the same defect, one of them counts it and the others refer to it.

## Rules and where they come from

The [rule catalog](quality-rules.md) lists all 112 rules with their limits, reasons and advice. It is created from the rules
themselves, and a test keeps both equal.

Each rule states its basis:

| Basis | Meaning |
|---|---|
| **Requirement** | The named document demands it for logs that claim to follow it |
| **Advice** | The rule builds on the named document, but the document does not demand it in this form |
| **Log Detective** | Our own recommendation |

**Every limit, weight and grade is our own**, also for rules with a document. None of these documents defines a score.

| Document | What it is used for |
|---|---|
| [OpenTelemetry Logs Data Model](https://opentelemetry.io/docs/specs/otel/logs/data-model/) | Which parts a record has: time, severity, body, resource, trace context |
| [OpenTelemetry Semantic Conventions](https://opentelemetry.io/docs/specs/semconv/) | Common names of fields |
| [W3C Trace Context](https://www.w3.org/TR/trace-context/) | The form of trace IDs and parent IDs |
| [OWASP Logging Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html) | What must not be logged, and which events should be |
| [RFC 3339](https://www.rfc-editor.org/rfc/rfc3339) and [RFC 8259](https://www.rfc-editor.org/rfc/rfc8259) | The form of times and of JSON |

Plugins can add their own rules: [Extending Log Detective](extending.md#a-rule-for-the-log-quality-analysis).

## Profiles

A profile says what good logs mean for one kind of system: weights, rules, limits and expected fields. Ten profiles come with the
application; the [catalog](quality-rules.md#profiles) shows what each of them changes.

| Your system | Profile |
|---|---|
| Not sure | General Purpose |
| In operation, with on-call duty | Production Applications |
| Developer machine or test system | Development Environment |
| Many services for one request | Distributed Microservices |
| Old application with plain text | Legacy Applications |
| Web application or API | HTTP/API Services |
| Jobs and schedules | Background Workers |
| Kafka, RabbitMQ and other brokers | Event-Driven Systems |
| Instrumented with OpenTelemetry | OpenTelemetry-Oriented |
| You only look for confidential values | Security and Privacy Review |

### Make your own

Open **Profiles & Settings**, choose the closest profile and press **Copy**. A built-in profile itself never changes.

| Tab | What you set |
|---|---|
| **General** | Weights of the categories, the smallest number of records, and whether every record belongs to an operation |
| **Rules** | Switch a rule off, change its weight, its tolerated share and its limit |
| **Fields and levels** | Fields that records should have, more names for known fields, and the meaning of unusual level names |
| **Confidential values** | Own patterns and field names, and values that are harmless |
| **Exceptions** | A rule that is not applied to one service, with the reason |
| **Words** | Patterns that recognise a beginning, a success, a failure or a retry. Change them when your messages are not in English |

New weights and limits apply at once, without reading the logs again. Other changes need a new analysis; the page says so.

**Export…** writes profiles to a file for colleagues, and **Import…** reads it. A profile contains only data, never code. Its
regular expressions have a time limit, and a file with mistakes is refused with a list of them.

This file makes a profile for a payment service. Everything that is not mentioned keeps its default:

```json
{
  "logDetective": "quality-profiles",
  "version": 1,
  "items": [
    {
      "id": "payments",
      "name": "Payment services",
      "description": "Our payment services and their workers",
      "basedOn": "production",
      "weights": { "Security": 25, "Correlation": 20 },
      "minimumSample": 50,
      "expectedFields": [
        { "name": "service" },
        { "name": "trace_id" },
        { "name": "payment_id", "type": "Text", "service": "payments-api" }
      ],
      "fieldAliases": { "trace_id": [ "x-trace" ] },
      "severityMappings": { "NOTICE": "Information" },
      "rules": [
        { "ruleId": "ERR-003", "weight": 4 },
        { "ruleId": "SEV-005", "isEnabled": false },
        { "ruleId": "TIME-003", "values": { "tolerated": "5", "limit": "50" } }
      ],
      "exceptions": [
        { "ruleId": "COR-001", "service": "scheduler", "reason": "Starts its jobs without a request" }
      ],
      "sensitivePatterns": [
        { "name": "Contract number", "pattern": "\\bCN-\\d{8}\\b" }
      ],
      "allowedValues": [ "^test-.*@example\\.com$" ]
    }
  ]
}
```

`basedOn` only tells which defaults **Restore defaults** brings back. The profile does not inherit from it.

## Confidential values

- Secrets (passwords, tokens, keys, connection strings, session IDs) and personal data (e-mail addresses, phone numbers, card
  numbers, personal identifiers) are separate findings.
- Every value is **masked before it enters a result**, whatever the masking setting of the application is. Lists, details, the
  clipboard, reports and saved results never contain the original.
- A found value may be a false alarm. Log Detective never tries out a credential and never sends anything to another system.
- **Open records** shows the original records in the Log Explorer, where the masking of the application applies.
- Values that are already replaced, such as `***`, and obvious placeholders are not reported.

If a real secret was found, replace it. Removing it from the logs is not enough, because copies and backups remain.

The analysis cannot say whether you comply with a law such as the GDPR or with PCI DSS.

## Volume and cost

**Volume & Noise** groups messages by their template and shows which ones take the most space. Tick templates that could be
left out to see how much volume they save.

For the cost, enter your own prices per gigabyte, the days of storage and the size after compression. The estimate assumes that
the analyzed period is typical and that a month has 30 days. All assumptions are listed next to the result. Indexes, replicas,
network traffic, queries and discounts are not included. At least ten minutes of logs are needed.

## Save, compare, report

**Compare** keeps results in the workspace on your computer, without texts of records and without values of fields. By default the
newest 50 are kept.

![Comparison of two results](assets/screenshots/log-quality-compare.png)

| Change | Meaning |
|---|---|
| New, Resolved | A finding that appeared or disappeared; the rule was checked both times |
| Worse, Better | The affected share changed clearly |
| Unchanged | A small difference, or one that chance could explain |
| Now checked, No longer checked | Checked in only one of the results. *No longer checked* is not an improvement |

A change is clear when the share differs by at least a tenth of the larger one, and a two-proportion test finds a distance of at least
2.58 standard errors. Chance alone causes such a distance in about 1 of 100 cases. Different profiles, ways of reading, sources or
rule versions are named as a warning, because then the logs need not be the reason for a difference.

**Report…** saves the result:

| Format | Content |
|---|---|
| PDF, HTML | For people: score, findings, advice, masked examples; cost and comparison if you want them |
| JSON | The complete result for programs |
| CSV | The findings as a table |

The page **Report** can also include the quality in an investigation report.

## Speed and memory

All rules share one pass over the records. The memory depends on the number of different fields, templates and services, which are
limited, and not on the size of the logs. Measured numbers are in [Measurements](platform/benchmarks.md#log-quality).

- Start with a **Quick scan** when the logs have several gigabytes, and then narrow the period.
- **Examples per finding** in *Profiles & Settings* (30 by default) changes how many records you can open from a finding.
- **Stop** keeps what was analyzed so far, marked as incomplete.

## Limits

- Only what was logged can be judged. An error that nobody logged is invisible.
- Rules about messages know English words. Change the patterns under **Words** for other languages.
- Whether a level or a message is *right* depends on the application. Such rules are suggestions.
- When a source delivers records without their original text, some rules about times and structure cannot be checked.
- A number that had to be estimated, such as the count of many different values, is marked.
- In the live tail the first records of an operation may be missing, so rules about complete operations are less reliable there.
- The quality is not a security audit. Unknown kinds of secrets are not found; add your own patterns.
