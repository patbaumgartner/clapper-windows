# Event log reference

The event log (`takes/<take-id>/events.jsonl`) is the record of **what happened** during a take — the data that
lets Clapper reason about edits instead of guessing from words. One JSON object per line, append-only.

## Common fields

| Field | Type | Meaning |
|---|---|---|
| `t` | number | Seconds since the take started |
| `kind` | string | `command`, `focus`, `typing`, `click`, `marker`, `note` |

## Per-kind fields

### `command` — a terminal command ran
| Field | Type | Meaning |
|---|---|---|
| `command` | string | The command line, **secret-masked before writing** |
| `exitCode` | int? | Process exit code; absent while still running |
| `durationMs` | long? | How long it ran |

```json
{"t":12.4,"kind":"command","command":"./mvnw test","exitCode":0,"durationMs":19700}
```

This is the event that turns a 19.7-second silence into a *speed-up* instead of a cut.

### `focus` — the focused window changed
| Field | Type | Meaning |
|---|---|---|
| `app` | string? | Process name (e.g. `idea64`, `Code`) |
| `windowTitle` | string? | Window title |
| `file` | string? | File in focus (from an editor extension, future) |
| `line` | int? | Line in focus (future) |

```json
{"t":25.0,"kind":"focus","app":"Code","windowTitle":"OrderService.java - demo","file":"OrderService.java","line":44}
```

### `typing` — the user typed (count only)
| Field | Type | Meaning |
|---|---|---|
| `charCount` | int? | Characters typed in this bucket. **Never the content.** |

### `click` — the user clicked (count only)
| Field | Type | Meaning |
|---|---|---|
| `count` | int? | Clicks in this bucket |

### `marker` — a flag
| Field | Type | Meaning |
|---|---|---|
| `label` | string? | e.g. `retake`, or a chapter title |
| `text` | string? | For `retake`: `start` or `end` |

```json
{"t":40.0,"kind":"marker","label":"retake","text":"start"}
```

### `note` — free text
| Field | Type | Meaning |
|---|---|---|
| `text` | string? | The note (masked) |

## Secret masking

Before any free-text field (`command`, `windowTitle`, `text`, `label`) is written, it passes through
`SecretMasker` ([source](../src/Clapper.Core/Logging/SecretMasker.cs), [tests](../tests/Clapper.Core.Tests/SecretMaskerTests.cs)).
Masked shapes include:

- OpenAI-style keys (`sk-…`), GitHub tokens (`ghp_`, `github_pat_`, `gho_`, `ghs_`), GitLab (`glpat-`),
  AWS (`AKIA…`), Slack (`xox…`)
- `Bearer …` tokens
- `password=`, `token=`, `secret=`, `api_key=`, `access_key=`, `private_key=` (and `: ` variants)
- URL basic-auth (`https://user:pass@…`)
- `Password=` inside connection strings

Everything else is left alone — masking targets secret *shapes*, not prose.

## Writing events

- **CLI:** `clapper log <project> --take <id> --kind command --command "…" --exit 0`
- **MCP:** `flag_retake` (markers); more event-logging tools may be added.
- **Shell hook:** `tools/shell/Clapper.Shell.psm1` — a PowerShell module that emits command start/end
  automatically.
- **Editor extension (planned):** focus events with file + line.