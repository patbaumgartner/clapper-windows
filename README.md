# Clapper

**The open-source screen recorder for Windows that knows what you did — not just what you said.**

Clapper records your screen, camera and voice while keeping a log of what happened — every terminal command and its exit code, every test run, the file and line you were working on. Then your own AI agent (Claude Code, Codex, Cursor…) reads that log and proposes edits. You review every change. Nothing leaves your machine. Ever.

> **Status: early, working software.** The engine, MCP server, CLI and the Windows desktop app are
> implemented and tested (151 tests, including real recordings and a full record→rough-cut→export
> pipeline). The desktop app is new in 0.2.0 —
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
dotnet test Clapper.slnx        # 151 tests, including real recordings and a full end-to-end pipeline
```

## See the whole loop in 30 seconds

No camera, no mic, no recording needed — `demo` synthesizes a 40-second take with fillers, a restart, a build wait
and a secret in a command line, then rough-cuts, accepts and exports a real MP4:

```powershell
dotnet run --project src/Clapper.Cli -- demo
```

You get:

```
Rough cut proposed 4 edits:
  rc-001  Cut         0.0s–   3.0s  restart: "So today we..." is tried again right after
  rc-002  Cut         5.9s–   6.4s  filler word: "um"
  rc-003  SpeedUp    12.0s–  20.0s  "./mvnw test" ran for 8.0s — sped up 4x instead of cut
  rc-004  Cut        23.8s–  40.0s  dead air at the end: 16.4s
Accepted 4 edits — the 40s take became 14.3s (25.7s saved).
```

## Connect your AI agent

See the [agent guide](docs/agent-guide.md) — Claude Code, Codex, Cursor and any other MCP client, with copy-paste
commands for `clapper mcp`.

## What works today

| Area | State |
|---|---|
| Event log (commands with exit codes, focus, typing counts) with secret masking | ✅ implemented, tested |
| Rough cut engine: fillers, pauses, dead air, restarts, doubled words, build speed-ups | ✅ implemented, tested |
| Timeline compiler and ffmpeg export pipeline | ✅ implemented, tested |
| Crash-safe screen recording (15-minute chunks, mic and camera, window capture) | ✅ implemented, tested |
| MCP server with 20 tools (read, propose, dispose, export, log_event) | ✅ implemented, tested against live stdio |
| CLI: record, add, log, rough-cut, accept, export, demo, transcribe, mcp | ✅ implemented, 151 tests |
| Local transcription (whisper.cpp) | ✅ core parser tested, CLI wired |
| Chapters: proposed from event log, embedded in every export, YouTube-ready text | ✅ implemented, tested |
| Title overlays (lower thirds) and brand kit colors in exports | ✅ implemented, tested |
| Windows desktop app (WPF): record, review, export — the full loop in one window | ✅ implemented (0.2.0) |
| Shell hook for automatic command logging | ✅ available in `tools/shell/` |

Everything above marked ✅ runs without modification and is covered by tests.

## Project layout

```
src/
  Clapper.Core/        domain, engines, storage (net10.0, no dependencies)
  Clapper.Mcp/         MCP server (net10.0)
  Clapper.Cli/         clapper CLI and ingest command
  Clapper.App/         WPF desktop app (net10.0-windows)
docs/
  adr/                 architecture decision records
  use-cases.md         what works, proven by tests
  agent-guide.md       connecting Claude Code / Codex / Cursor
  privacy.md           local-first, no cloud promise
tools/shell/           PowerShell shell hook
.github/workflows/    CI, CodeQL, dependabot, release
```

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).