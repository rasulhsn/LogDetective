# Release 0.3.0: plan and progress

Audience: engineers working on Log Detective. This file holds the plan and the state of the work, so that it can be continued at any time.

Branches: `release/0.3.0` collects the release. Each feature has its own branch: `feature/clock-analysis`, `feature/remote-sftp`,
`feature/log-quality`.

Baseline on 29 December 2026 (`abba3e3`): build without warnings; 601 tests passed, 10 skipped (8 need real servers, 2 draw pictures).

## Design in short

| Feature | Reuses | New |
|---|---|---|
| Clock analysis | `RelationshipEngine`, `ClockCorrection`, `SpanTiming`, timeline, replay, traces | `Application/Clocks`: constraints between clocks, estimates, evidence levels, one `RecordClock` that every view asks for the time |
| SSH/SFTP | Parsers, `LineReader`, `TailStreams`, `ISecretStore`, `QueryOrchestrator` | `Application/Remote` (contracts), `Infrastructure/Sftp` (SSH.NET), a wizard |
| Log quality | `TemplateMiner`, `RelationshipEngine`, `SensitiveDataMasker`, clock analysis, report writers | `Application/Quality`: rules, one shared pass, scoring, profiles, snapshots, comparison |

Decisions that must hold:
- A record is never changed. A corrected time is calculated when a view asks for it, so it cannot be applied twice.
- `timestamp` always means the original time. The corrected time has its own name.
- An offset is reported only when the records rule out synchronized clocks. A difference in one direction gives a limit, not a value.
- An unknown or changed host key ends the connection attempt. Only the user can trust a key.
- Quality rules share one pass over the records. State is bounded; everything estimated is marked as estimated.
- Evidence of the quality analysis is masked before it is stored, whatever the masking setting is.

## Progress

- [x] 1. Architecture review and baseline
- [x] 2. Clock analysis: engine, corrected timeline, page, tests. Described in `docs/clock-analysis.md`. After this phase: build without warnings, 649 tests passed, 10 skipped
- [x] 3. SSH/SFTP: profiles, authentication, host keys, sessions. Described in `docs/remote-files.md`
- [x] 4. SSH/SFTP: explorer, reading, live tail, wizard, tests. After this phase: build without warnings, 736 tests passed, 10 skipped
- [ ] 5. Log quality: rule engine and scoring
- [ ] 6. Log quality: built-in rules
- [ ] 7. Log quality: pages
- [ ] 8. Log quality: reports, snapshots, comparison
- [ ] 9. Performance and regression tests
- [ ] 10. Documentation, website, pictures, final check
