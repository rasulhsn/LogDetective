# Security

## Report a problem

Please do **not** open a public issue for a security problem. Use **Security › Report a vulnerability** on the
[GitHub page of the project](https://github.com/rasulhsn/LogDetective/security). The report is visible only to the maintainer.

Helpful details: the version or commit, the steps, and what an attacker could achieve. Remove real log data and passwords.

## Supported versions

The project is an early preview. Only the newest state of the `main` branch receives fixes.

## Especially interesting

- A log file, archive or server response that runs code, uses up memory or stops the application
- Any way in which a source is changed
- Passwords or tokens in exports, reports, diagnostic logs, or sent to a wrong server
- A plugin that runs without having been allowed

A plugin that the user has allowed runs with the rights of the user. That is known and
[described](docs/privacy-and-security.md#plugins).
