# Clapper

**The open-source screen recorder for Windows that knows what you did — not just what you said.**

Clapper is the Windows equivalent of [Wrap](https://thatsawrap.video) by Dan Vega: it records your screen, camera
and voice while keeping a log of what happened — every terminal command and its exit code, every test run, the file
and line you were working on. Then your own AI agent (Claude Code, Codex, Cursor…) reads that log and proposes edits.
You review every change. Nothing leaves your machine. Ever.

> **Status: early, working software.** The engine, MCP server and CLI are implemented and tested (100 tests,
> including a full record→rough-cut→export pipeline). The Windows desktop app is in active development —
> see [Status](#status) and the [roadmap ADRs](docs/adr).

---

## Why another recorder?

Most tools only have the transcript. They hear *"okay, so that passed"* and guess.

Clapper also keeps the **event log**:

| What other tools see | What Clapper sees |
|---|---|
| `"...and now we run the tests. Okay. Okay, so that passed."` → *guess: cut the pause* | `12:04 terminal ./mvnw test` → `12:23 exit 0 (19.7s)` → `12:25 focus OrderService.java:44` → *know: speed the test run up 4x, then zoom on line 44* |

That log powers edits that are **reasoned about instead of guessed**:

- Builds and test runs get **sped up, not cut** — viewers still see them finish.
- Pauses, dead air, filler words (*um, uh, äh…*) and **restarts** are proposed for removal.
- The agent can **zoom onto the line of code you were typing** and **blur secrets on screen**.
- Secrets in command lines are **masked before they ever touch disk**.

## The loop

```
Record  →  Event log + transcript  →  Agent proposes  →  You review  →  Export
 (screen,          (local,              (rough cut or       (every change    (YouTube, Shorts,
  camera, mic)      secrets masked)      your agent)         waits for yes)    LinkedIn, X)
```

1. **Record like you always do.** Whole screen, one window, plus camera and mic. Clapper logs commands, test runs,
   focus and typing counts as you go.
2. **Your agent proposes the edit.** Ask Claude Code, Codex or Cursor — they talk to Clapper over
   [MCP](docs/agent-guide.md). Or click **rough cut** for an automatic first pass with no agent at all.
3. **You approve.** Every proposed change waits for your yes. Preview it, accept it, undo it by name.
4. **Export** for YouTube, Shorts, LinkedIn or X — rendered locally with ffmpeg.

## Quick start

Requirements: **Windows 10/11 x64**, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
(to build from source), [ffmpeg](https://ffmpeg.org/download.html) on PATH. Optional:
[whisper.cpp](https://github.com/ggerganov/whisper.cpp) for local transcription.

```powershell
git clone https://github.com/patbaumgartner/clapper-windows.git
cd clapper-windows
dotnet build Clapper.slnx
dotnet test Clapper.slnx
```

See the whole loop work in 30 seconds — a synthetic 40s take gets rough-cut and exported for real:

```powershell
dotnet run --project src/Clapper.Cli -- demo
```

Then connect your agent:

```powershell
claude mcp add clapper -- dotnet run --project src/Clapper.Cli -- mcp
```

…or see the [agent guide](docs/agent-guide.md) for Codex, Cursor and the exact tool list.

## What works today

| Area | State |
|---|---|
| Event log (commands + exit codes, focus, typing counts, markers) with **secret masking before disk** | ✅ implemented, tested |
| **Rough cut engine**: fillers, pauses, dead air, restarts, doubled words, build speed-ups, flagged retakes | ✅ implemented, tested |
| **Timeline compiler** (cuts, speed-ups, zooms, blurs, chapters → render plan) | ✅ implemented, tested |
| **ffmpeg export pipeline** (trim / setpts / atempo / crop / blur / concat, 4 profiles) | ✅ implemented, tested end-to-end |
| **MCP server** (18 tools, stdio) for Claude Code, Codex, Cursor, … | ✅ implemented, tested against a real JSON-RPC client |
| **CLI**: `new`, `list`, `info`, `demo`, `rough-cut`, `export`, `transcribe`, `log`, `mcp` | ✅ implemented, tested |
| **Local transcription** via whisper.cpp (parser + CLI wiring) | ✅ implemented; model download documented |
| **Windows desktop app** (WPF): capture via Windows.Graphics.Capture + WASAPI + MediaCapture, preflight, crash-safe takes, review UI | 🚧 in development — [ADR-0012](docs/adr/0012-screen-capture-approach.md) |
| Shell integration (PowerShell hook that logs commands automatically) | 🚧 planned — [use case UC-14](docs/use-cases.md) |
| VS Code extension (file + line focus events) | 🚧 planned |
| Courses, remixes (Shorts from one project), brand kits in the UI | 🚧 planned |

Everything above marked ✅ runs on the CLI today and is covered by the test suite
(`dotnet test Clapper.slnx` — 100 tests).

## Privacy

- **Local-first, no cloud, no telemetry, no account.** Recordings, transcripts and logs stay in
  `%USERPROFILE%\Videos\Clapper` (configurable).
- **Secrets are masked before they hit disk** — API keys, tokens, passwords and connection strings in
  logged command lines are redacted by [`SecretMasker`](src/Clapper.Core/Logging/SecretMasker.cs).
- **Typing is counted, never recorded.** The event log stores *"typed 38 chars"* — never what you typed.
- Transcription runs locally with whisper.cpp. Your audio never leaves your machine.

Full statement: [docs/privacy.md](docs/privacy.md).

## Architecture

```
┌─────────────────────────────────────────────────────────────┐
│  Clapper.Cli (clapper)          Clapper.App (WPF, in dev)   │
│  new/list/info/demo/rough-cut/  capture · preflight ·       │
│  export/transcribe/log/mcp      review UI · brand kits      │
├──────────────────────────────┬──────────────────────────────┤
│  Clapper.Mcp                 │                              │
│  MCP stdio server, 18 tools  │                              │
├─────────────────────────────────────────────────────────────┤
│  Clapper.Core  (platform-independent, fully tested)         │
│  Domain · EventLog+SecretMasker · RoughCutEngine ·          │
│  TimelineCompiler · FfmpegCommandBuilder/Exporter ·         │
│  ProjectStore (files only) · WhisperTranscriptParser        │
└─────────────────────────────────────────────────────────────┘
```

The core has zero platform dependencies, so the same engine is exercised by tests on Linux, macOS and Windows.
Windows-only code (capture, WPF) lives behind interfaces and is built by CI on `windows-latest`.
Details: [docs/architecture.md](docs/architecture.md) and the [ADR log](docs/adr).

## Repository guide

| Path | What it is |
|---|---|
| [`src/Clapper.Core`](src/Clapper.Core) | Domain model, rough-cut engine, timeline, export, storage |
| [`src/Clapper.Mcp`](src/Clapper.Mcp) | MCP server (JSON-RPC over stdio) |
| [`src/Clapper.Cli`](src/Clapper.Cli) | The `clapper` command line, incl. `demo` |
| [`tests/`](tests) | 100 unit + end-to-end tests |
| [`docs/adr/`](docs/adr) | Architecture decision records — why things are the way they are |
| [`docs/use-cases.md`](docs/use-cases.md) | Use cases, with the tests that prove them |
| [`docs/agent-guide.md`](docs/agent-guide.md) | Hook up Claude Code / Codex / Cursor |
| [`.github/workflows/`](.github/workflows) | CI on Linux + Windows, CodeQL, releases |

## Contributing

Issues, PRs and ideas welcome — read [CONTRIBUTING.md](CONTRIBUTING.md) first. The project follows
[Clean Code](https://clean-code-developer.de) principles: small functions, honest names, tests for behavior
that matters, and warnings that fail the build.

## License

[Apache License 2.0](LICENSE) — free forever, no watermark, no license keys, no subscriptions.

## Acknowledgements

Clapper is an independent, unofficial implementation inspired by
[Wrap](https://thatsawrap.video) by [Dan Vega](https://www.danvega.dev), the Mac recorder that knows what you did.
Wrap is closed-source and macOS-only; Clapper brings the same workflow to Windows as free, open-source software.
Not affiliated with or endorsed by Dan Vega. The event-log idea, the "speed up, don't cut" philosophy and the
approve-everything workflow are his — the Windows implementation, the MCP server and the open-source licensing are here.