# Event log

`takes/<take>/events.jsonl` says **what happened** during a take: one JSON object per line, in UTF-8.

```json
{"t":12.4,"at":"2026-12-31T20:15:03.123+00:00","kind":"command","command":"./mvnw test","exitCode":0,"durationMs":19700}
{"t":32.1,"kind":"focus","app":"Code","file":"src/OrderService.java","line":44}
{"t":35.0,"kind":"marker","label":"chapter","text":"The checkout method"}
```

## Fields

| Field | Kinds | Meaning |
|---|---|---|
| `t` | all | Seconds from the first frame of the take. For a command, when it **started** |
| `at` | all | Wall-clock time, when known |
| `kind` | all | `command`, `focus`, `typing`, `click`, `marker` or `note` |
| `command`, `exitCode`, `durationMs` | command | Masked command line, exit code, run time. No exit code when it is not known for sure |
| `app`, `windowTitle` | focus | Program and window in front |
| `file`, `line` | focus | From an editor extension |
| `charCount` | typing | Keys pressed since the last entry. Never which ones |
| `count` | click | Number of clicks |
| `x`, `y` | click | Position as a fraction of the recorded picture. Only with click tracking switched on |
| `label`, `text` | marker, note | `chapter` with the title as text, or `retake` with `start` or `end`. Notes have only a text |

Readers must accept unknown fields and any capitalization of `kind`, and skip lines they cannot parse: a crash can leave half a line at the end.

## Who writes it

| Source | What |
|---|---|
| The app and `clapper record`, on Windows | Front window, key counts, and click positions if asked |
| The recording control | Chapters and retakes |
| [Shell hooks](../tools/shell/README.md) | Commands |
| [VS Code extension](../tools/vscode-clapper-extension/README.md) | File and line, chapters, retakes |
| `clapper log` and the MCP tools `log_event`, `flag_retake` | Anything |

Shells and editors know nothing about takes. They append to a **staging file**, `clapper-events.jsonl` in `%LOCALAPPDATA%\Clapper\staging`
(`~/.clapper/staging` on Linux and macOS, or `CLAPPER_STAGING_DIR`), with `at` instead of `t`. After a recording, Clapper takes over what happened
between its first and last frame. For an imported video, `clapper ingest` does the same. Running it twice adds nothing twice.

To write your own source, append lines like these. `at` is required, in UTC:

```json
{"at":"2026-12-31T20:15:03.123Z","kind":"command","command":"make","durationMs":4200,"exitCode":0}
```

## What it is used for

| Event | Suggestion |
|---|---|
| A command of 3 seconds or more, without speech over it | Speed-up |
| `retake` start and end | Cut |
| `chapter` | Chapter |
| Clicks with a position | Zoom, one per group of clicks in the same place |

## Secret masking

`command`, `windowTitle`, `file`, `label` and `text` pass through the
[masker](../src/Clapper.Core/Logging/SecretMasker.cs) before they are written. It replaces with `[redacted]`:

- known tokens: OpenAI, Anthropic, GitHub, GitLab, AWS, Google, Stripe, Slack, npm, Hugging Face, JSON web tokens, private keys
- values of names that sound secret, with any prefix or suffix: `GITHUB_TOKEN=…`, `password: "…"`, `AccountKey=…`
- options: `--password …`, `--client-secret …`, `curl -u user:…`
- `Bearer …` and `Basic …`
- passwords in URLs and signatures of signed URLs

It would rather mask too much. Known gaps: secrets without a telling name or shape, such as `mysql -psecret`.
The shell hooks apply the same rules before the staging file is written.
