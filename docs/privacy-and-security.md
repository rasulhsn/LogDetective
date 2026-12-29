# Privacy and security

## In short

- Log Detective runs on your computer. There is no account, no cloud service and no telemetry.
- It connects only to the sources that you add. The page *Sources* shows all of them.
- It never writes to a source, and never renames or deletes a log file.

## What is stored, and where

| What | Where |
|---|---|
| Workspaces, settings, history | `%LOCALAPPDATA%\LogDetective\logdetective.db` |
| Search indexes of large files | `%LOCALAPPDATA%\LogDetective\index\` |
| Copies of transferred parts of remote files, only if you switch them on for a source | `%LOCALAPPDATA%\LogDetective\remote-cache\`, up to 512 MB |
| Diagnostic logs of the application, 14 days | `%LOCALAPPDATA%\LogDetective\logs\` |
| Plugins | `%LOCALAPPDATA%\LogDetective\plugins\` |

Log records are not copied into the database, except bookmarks. Saved results of the quality analysis hold numbers, names and
references to records, but no text of a record and no value of a field. A search index holds times, levels and a compressed
fingerprint of the text (a Bloom filter), not the text itself; only the header line of formats such as CSV is kept. Diagnostic logs contain events of the application, never your log
records. To remove everything, delete the folder.

## Passwords and tokens

They are encrypted with Windows DPAPI for your user account. They never appear in workspace exports or diagnostic logs, and are
never sent over plain HTTP to another computer. HTTP redirects are not followed, so a server cannot pass them on.

The same protection holds passwords and passphrases of SSH connections, if you choose to keep them. Private keys stay in their
files. A server is contacted over SSH only after you confirmed its key, and a changed key stops the connection:
[Verify the server](remote-files.md#verify-the-server).

## Read-only access

| Source | How writing is prevented |
|---|---|
| Files | Opened for reading and shared, so the writing program is not disturbed |
| Remote files | Only SFTP requests that list and read; the interface of the application has no function to write, and no command is run on the server |
| Databases | One `SELECT` with parameters in a read-only transaction; other statements are rejected |
| Loki, Elasticsearch, Kubernetes, Docker | Only the parts of the interface that read |

Use an account that may only read. That protects you even if the application has a bug.

## Masking

Masking replaces sensitive values with a placeholder. It is **on by default in reports**. Switch it on in **Settings** to
apply it to the display and to exports as well.

| Rule | Hides |
|---|---|
| Secrets | Passwords, tokens and keys in text, private keys, AWS keys |
| Fields | The values of fields such as `password`, `api_key`, `authorization`, `cookie`; the list can be changed |
| Sessions | Session IDs, cookies, authorization headers and secrets in URLs |
| Personal data | E-mail addresses, card numbers, phone numbers and personal identifiers |
| Your own | Regular expressions |

The settings page has a field to try the rules. Masking recognises patterns; it cannot know every secret. Read a report before you
pass it on.

**Log Quality** always masks, whatever the setting is: a value is replaced before it enters a result, so lists, the clipboard,
reports and saved results never contain it. Credentials that it finds are never tried out. It does not decide whether you comply
with a law or a standard. See [Confidential values](log-quality.md#confidential-values).

## Untrusted logs

Logs often contain text from outside. Log Detective treats it as data:

- Regular expressions run in linear time or are stopped. The same holds for those in imported quality profiles.
- Archives, XML and binary messages are limited in size and depth. External XML entities are never loaded.
- CSV exports cannot start formulas in a spreadsheet.
- HTML reports contain no scripts and forbid them.
- The OpenTelemetry receiver listens only on this computer, only while a live tail is open, and refuses requests from web pages.

## Plugins

Plugins have the rights of your user account. None runs before you allow it, and a changed plugin must be allowed again. See
[extending.md](extending.md#safety).

## Report a security problem

See [SECURITY.md](../SECURITY.md).
