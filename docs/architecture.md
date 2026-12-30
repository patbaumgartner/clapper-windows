# Architecture

```
┌────────────────────────────────────────────────────────────────────┐
│                          User surfaces                             │
│                                                                    │
│   Clapper.Cli (clapper)              Clapper.App (WPF, in dev)     │
│   new · list · info · demo ·         capture · preflight ·         │
│   rough-cut · export · transcribe ·  review UI · brand kits ·      │
│   log · mcp                          courses · remixes             │
├────────────────────────────────────────────────────────────────────┤
│                        Clapper.Mcp                                 │
│            MCP stdio server · 20 tools · JSON-RPC 2.0              │
├────────────────────────────────────────────────────────────────────┤
│                       Clapper.Core                                 │
│              (net10.0 — runs and is tested everywhere)             │
│                                                                    │
│  Domain            Project, TakeMeta, Transcript, EventRecord,     │
│                    EditProposal, BrandKit, ExportProfile           │
│  Logging           EventLogWriter/Reader, SecretMasker             │
│  Editing           RoughCutEngine, TimelineCompiler                │
│  Export            FfmpegCommandBuilder, FfmpegExporter,           │
│                    IProcessRunner                                  │
│  Transcription     WhisperTranscriptParser                         │
│  Storage           ProjectStore (files only, atomic writes)        │
│  Stats             ProjectStats                                    │
└────────────────────────────────────────────────────────────────────┘
```

## The one rule that shapes everything

**The core has zero platform dependencies.** Everything Windows-specific (capture, WPF, WinRT) sits above the
core and talks to it through plain interfaces. Why:

1. All 100 tests run on any OS — an agent (or human) on any machine can prove its work.
2. CI verifies the Windows build on `windows-latest` without needing the core to know Windows exists.
3. The domain stays honest: if logic needs `System.Windows`, it is in the wrong place.

## How data flows

### Recording (the app and `clapper record`)
```
Windows.Graphics.Capture / WASAPI / MediaCapture
        → recorder state machine (preflight → recording → chunking → finalize)
        → take folder: video.mp4 (+ camera file), events.jsonl
```
The recorder writes 15-minute chunks so a crash leaves a usable file; finalize remuxes to MP4.
(ADR-0012.)

### Event logging
```
shell hook / editor extension / clapper log / MCP flag_retake
        → EventLogWriter  ── SecretMasker.MaskEvent ──►  events.jsonl (append-only)
```
(ADR-0005.)

### Transcription
```
video.mp4 → ffmpeg (16 kHz mono wav) → whisper-cli → JSON
          → WhisperTranscriptParser → transcript.json (words + segments)
```
(ADR-0011.)

### Editing
```
transcript.json + events.jsonl
        → RoughCutEngine (pure function)      → EditProposal[] (status: Proposed)
        → agent tools (propose_*)             → EditProposal[] (status: Proposed)
        → user accepts/rejects                → plan.json (Accepted only)
        → TimelineCompiler (interval math)    → RenderSegment[]
        → FfmpegCommandBuilder                → ffmpeg arguments
        → FfmpegExporter (IProcessRunner)     → exports/*.mp4
```
Every arrow is a pure function or a file operation; every step is tested. (ADR-0007, ADR-0008.)

## Project layout

```
src/
  Clapper.Core/        domain + engines + storage (net10.0, no dependencies)
  Clapper.Mcp/         MCP server (net10.0, depends on Core)
  Clapper.Cli/         clapper executable (net10.0, depends on Core + Mcp)
  Clapper.App/         WPF desktop app (net10.0-windows, depends on Core)
tests/
  Clapper.Core.Tests/  domain, engines, store, masker, whisper parser (112 tests)
  Clapper.Mcp.Tests/   protocol + tool behavior (22 tests)
  Clapper.Cli.Tests/   CLI + full-pipeline end-to-end with real ffmpeg (17 tests)
docs/
  adr/                 architecture decision records
  use-cases.md         what works, proven by which test
  agent-guide.md       connecting Claude Code / Codex / Cursor
  getting-started.md   install, build, first recording
  privacy.md           the local-first promise in detail
  event-log.md         event format reference
  mcp-tools.md         tool reference for agent authors
tools/
  shell/               PowerShell event-log hook
```

## Key types

| Type | Responsibility |
|---|---|
| `ProjectStore` | All file I/O: projects, takes, transcripts, events, proposals, plan, brand kits. Atomic writes, unique ids. |
| `RoughCutEngine.Propose` | Pure function: transcript + events + duration → proposals. Never applies anything. |
| `TimelineCompiler.Compile` | Pure function: accepted edits → atomic `RenderSegment` list. |
| `FfmpegCommandBuilder.BuildExportArguments` | Pure function: segments + profile → ffmpeg argv. |
| `FfmpegExporter` | Thin: probe, ensure output dir, run ffmpeg via `IProcessRunner`. |
| `SecretMasker` | Pure function: text → text with secrets redacted. The only place masking happens. |
| `McpServer` | JSON-RPC dispatch; tools are data (`Tool` records), not reflection magic. |

## Testing philosophy

See [ADR-0009](adr/0009-verification-strategy.md). In short: behavior that matters gets a test; agent output
counts when a test, build, or rendered file counts it; the demo pipeline renders a real MP4 in CI.