# ADR-0005: The event log is the differentiator — and secrets are masked before disk

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

Wrap's core insight: a transcript only knows what was *said*; a tutorial also needs to know what was *done*.
Other AI video editors guess from words. Clapper should know. But the log captures command lines, and command
lines carry tokens — a logging feature that leaks secrets would be worse than no logging feature.

## Decision

1. **The event log is a first-class domain object**, not a debug leftover. Kinds:
   - `command` — command line, exit code, duration (the build/test signal)
   - `focus` — app, window title, and (when an editor extension reports it) file + line
   - `typing` — character *counts* per bucket; never content
   - `click` — counts; positions only when the user switches them on ([ADR-0014](0014-activity-log.md))
   - `marker` — user/agent flags (e.g. `retake` start/end, chapter markers)
   - `note` — free text
2. **Every free-text field passes through `SecretMasker` before it is written.** Masked shapes include:
   OpenAI-style keys (`sk-…`), GitHub tokens (`ghp_`, `github_pat_`, `gho_`, `ghs_`), GitLab (`glpat-`),
   AWS (`AKIA…`), Slack (`xox…`), `Bearer …`, `key=value`/`key: value` pairs for password/token/secret/api_key…,
   URL basic-auth, and `Password=` in connection strings. Replacement is the literal `[redacted]`.
3. **Masking is conservative on purpose.** `token the API gave you` (prose) is *not* masked; only
   `key=value` / `key: value` shapes and known token formats are. Guessing on prose would redact half of every
   tutorial and train users to ignore the masker.
4. **The log is append-only JSONL** (ADR-0004) so agents can stream it and so a crash loses at most one line.

## Consequences

- Positive: the rough cut can tell a build wait from dead air; the agent can zoom on the typed line; users can
  trust the log folder.
- Positive: masking is a pure function with a dedicated test table — easy to extend, easy to verify.
- Negative: a novel secret shape slips through until a pattern is added. Mitigation: the masker is the only place
  to extend, tests pin the behavior, and typing/click content is never logged at all.
- Negative: focus events without the VS Code extension carry window titles only, not file and line.

## Amended in 0.3.0

The first rules missed common cases: `GITHUB_TOKEN=…` (a word boundary does not separate `_` from `T`), `--password secret`,
`curl -u user:secret`, quoted values with spaces, and most vendors' tokens. The masker now leans towards masking too much inside
commands, and still leaves prose alone. [The event log page](../event-log.md#secret-masking) lists what is covered and what is not.

The shell hooks write to disk before Clapper sees anything, so they mask too. Their rules mirror `SecretMasker.cs` and change with it.
