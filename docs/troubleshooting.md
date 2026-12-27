# Troubleshooting and FAQ

## A search finds nothing

1. Is the source ticked in the side panel, and enabled on the Sources page?
2. Look at the line above the table. It says whether the source failed or timed out.
3. Remote sources search only the last 24 hours when no time range is given. Choose a longer one.
4. Are level chips switched off? Records without a recognisable level belong to *Unknown*.
5. For databases: has the column mapping been confirmed?

## The result is marked as incomplete

The reason is shown next to it. Usual causes: the maximum number of results, a timeout, or a source that failed. Narrow the time range,
or raise the limits in **Settings**.

## Records are shown wrongly

| Problem | Solution |
|---|---|
| All records are *Unknown* or have no time | Choose the **Format** of the source yourself, or make a [parser profile](formats.md) |
| Lines of one record are separate | Set the **record start pattern** of the source |
| Times are off by some hours | Set **Timestamps without zone are** for the source |
| Strange letters | Choose the **Encoding** of the source |

## A page is empty although the logs contain errors

Error Analysis, Investigate, Findings and Analytics work on the records of the last search. Run a search without filters first.

## Investigate shows no transactions

The records share no identifier. Check in the detail panel whether there is a trace or correlation ID. If records are related by another
value, such as an order number, add a [correlation rule](extending.md#correlation-rule).

## A connection fails

| Message or situation | Solution |
|---|---|
| Certificate not trusted | Install the certificate of your organisation. For test systems only: accept invalid certificates in the source |
| Credentials are not sent over HTTP | Use HTTPS |
| The server redirects | Enter the new address that the message names |
| Docker is not reachable | Start Docker Desktop |
| Kubernetes | Start `kubectl proxy` and use `http://localhost:8001` |
| Windows Security channel | Start as administrator, or join the group *Event Log Readers* |

## Windows warns about an unknown publisher

The files are not signed yet. Compare the checksum as described in [getting started](getting-started.md#2-install), then choose
**More info** and **Run anyway**.

## The application does not start

Start it with `LogDetective.exe --no-plugins`. If that works, a plugin is the reason. Otherwise, look at the newest file in
`%LOCALAPPDATA%\LogDetective\logs`.

## Questions

**Does it run on Linux or macOS?**
Not yet. The user interface is built with WPF, which exists only on Windows.

**How large may a file be?**
There is no fixed limit. A file is read as a stream, so its size does not decide the use of memory; the number of results does.
See the [measurements](platform/benchmarks.md) for 100 MB files.

**Does it use AI?**
No. Every result follows fixed rules, and the same records always give the same result.

**Does it change my logs?**
No. See [privacy and security](privacy-and-security.md).

**Can it run unattended or send alerts?**
No. It is a tool for investigations, not for monitoring.

**Where can I report a problem?**
Open an [issue](https://github.com/rasulhsn/LogDetective/issues). Remove private data from log samples first.
