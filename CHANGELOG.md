# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.3.0] - 2026-12-31

### Added

- **A new desktop app.** A player shows the take the way the finished video will look, with cuts, speed-ups, zooms, titles and your camera. Below it a
  timeline with one color per kind of edit, beside it suggestions you accept or keep as is. Add your own edits, drop videos into the window, watch an
  agent's suggestions arrive. Light and dark, following Windows.
- **Edits you can move.** Drag the edges of an edit or the dot of a chapter, take anything back with Ctrl+Z, review with Enter and Delete.
- **A small recording control** that stays on top and is left out of the video: chapters, slips, stop, each with a shortcut.
- **Full frame rate on large screens.** The graphics card records and encodes; a 3840 × 2400 screen went from about 6 to 30 frames per second.
- **The sound of your PC** in the recording, without a virtual cable: "Record the sound of this PC" or `--system-sound`. Also on Linux.
- **Captions** as SRT or VTT, or in the picture, in step with the edits.
- **Your camera** as a round bubble in a corner, cut together with the screen.
- **Smooth zooms**, and suggestions for them where you click, if you switch that on.
- **Several takes in one video**, each with its own edits: **All takes, in order** in the app, `export --all-takes` or `--takes` on the command line,
  `takeIds` for agents. Takes without sound or with another size fit in, chapters and captions move along.
- **Cleaner sound** (`--clean-voice`), a **soft background** for vertical videos, a **logo** and **GIF** export.
- **The front window and key counts** are logged while recording on Windows. Never which keys.
- **Shell hooks for bash and zsh**, for WSL and Git Bash too, and a **VS Code extension** that logs file and line. Their events join a recording by themselves.
- **Recovery** of recordings that were interrupted, at the next start or with `clapper recover`.
- Command line: `doctor`, `devices`, `captions`, `recover`, `delete`, `accept --all` and several ids at once, `--monitor`, export progress and Ctrl+C.
- Agents: `get_frame` returns the image; new `create_project`, `import_video`, `transcribe` and `get_captions` (24 tools).
- Recording on Linux with X11. Downloads for Windows and Linux on ARM64 and for Intel Macs, with checksums and attestations.
- A **snapshot** release that is rebuilt with every change on `main`.
- A new icon.

### Changed

- Only the main monitor is recorded unless you choose otherwise; `--monitor all` brings back the old behavior.
- `accept` prints one line per edit. Unknown option values are errors.
- Whisper detects the language unless you pass `--language`, and the largest installed model is used unless you pass `--model`.
- A command line can also find ffmpeg in the usual install folders. `CLAPPER_FFMPEG`, `CLAPPER_FFPROBE` and `CLAPPER_WHISPER` name others.

### Fixed

- **Titles made every export on Windows fail.** So did hiding an area lower than about 40 pixels.
- **When two areas were hidden at the same time, only the first one was.** Hidden areas are now replaced by a few averaged colors.
- **Secrets that were not masked:** `GITHUB_TOKEN=…`, `--password …`, `curl -u …`, quoted values with spaces, and many vendors' tokens.
- **The PowerShell hook never logged anything usable:** its lines were not valid JSON, and it logged the end of a command as its start and every failed cmdlet as a success.
- **Exports of some mono recordings never finished** with ffmpeg 9, and recording with a mono microphone could hang the same way. Mono sound is now
  exported at 128 kbit/s and recorded at 160 instead of 192.
- The rough cut of a second take overwrote the suggestions of the first, accepted ones included.
- A take was lost when you selected another project before pressing Stop. The timer in the app stood still, and takes over a minute showed the wrong length.
- `--language` was not passed on to whisper, pauses inside a sentence were not found, and pause cuts could clip the last word.
- Several hundred cuts exceeded the command line limit of Windows. Cutting everything exported the whole take.
- **The voice could be up to two seconds ahead of the picture**, because the microphone started later than the screen.
- Microphones and cameras with umlauts in their names could not be used.
- ffmpeg could swallow requests to the MCP server. Ids from agents could point outside the project folder.
- Every export had a chapter named "Start", even without chapters. Chapter titles with `=`, `;` or `#` were cut off.

## [0.2.0] - 2026-12-30

### Added
- **Windows desktop app (WPF)**: the full loop in one window — create projects, record screen (+ mic,
  camera) with a live elapsed timer, run the rough cut, accept/reject/undo proposals one by one, and
  export. Imports existing videos as takes. Closes gracefully mid-recording (the current chunk is
  finalized, not lost). Same Clapper.Core engines as the CLI and MCP server.
- **Crash-safe recording** (`src/Clapper.Core/Recording/`): ffmpeg gdigrab capture written as
  15-minute MP4 chunks; a crash only ever loses the chunk being written. `RecordingService`
  orchestrates record → finalize → save, skips a truncated last chunk after a crash, and pins the
  GOP to chunk boundaries. Supports window capture, mic (default or named device) and camera as a
  separate `camera.mp4`, plus a synthetic test pattern for tests and CI.
- **`clapper record`**: record from the command line (`--test-pattern --mic --duration N` for
  scripts and tests).
- **`clapper add`**: import existing MP4s as takes — the original file is copied, never moved.
- **Chapters**: proposed from the event log (every command becomes a candidate chapter), embedded
  into exported MP4s via ffmetadata, and shown as copy-ready YouTube text in the app and CLI.
- **Title overlays**: lower-third titles from accepted title proposals, rendered with drawtext;
  brand kit colors drive letterbox and title box.
- **`log_event` MCP tool**: agents can record what happened during a recording (command, exit code,
  focus, note) — full event-kind support with secret masking.
- **`propose_title` MCP tool** and title proposals in the rough-cut engine.
- **Transcript-less rough cut**: with no transcript, proposals come from the event log alone
  (chapters, retakes, build speed-ups) — a recorded coding session is already editable.
- **`ExportService`**: one export pipeline shared by CLI, MCP server and app, with warnings
  (a failed chapter embed is a warning, not a failure).
- Release workflow now publishes the WPF app as `clapper-app-<tag>-win-x64.zip`.

### Changed
- MCP server: 18 → 20 tools; `propose_chapter` accepts point chapters (`start == end`).
- `clapper` ingest writes through `EventLogWriter` (correct camelCase, secret masking, idempotent
  deduplication by timestamp + command).
- 100 → 151 tests (112 core, 22 MCP, 17 CLI end-to-end), all running ffmpeg for real: recordings,
  crash recovery, chapter embedding, multi-profile export verified with ffprobe.

## [0.1.0] - 2026-12-28

### Added
- **Clapper.Core**: platform-independent domain model (Project, TakeMeta, Transcript, EventRecord, EditProposal,
  BrandKit, ExportProfile), file-based `ProjectStore` with atomic writes, and `ProjectStats`.
- **Event log** with append-only JSONL storage and `SecretMasker` that redacts API keys, tokens, passwords and
  connection strings before anything reaches disk.
- **Rough-cut engine**: filler words, pauses, dead air, restarts (do-over + tail-repeat patterns), doubled words,
  flagged retakes, and build/test speed-ups ("sped up, not cut") — all as reviewable proposals.
- **Timeline compiler**: interval-based resolution of overlapping cuts, speed-ups, zooms and blurs into render
  segments.
- **ffmpeg export pipeline**: pure command builder + thin exporter; trim/retime/atempo/crop/boxblur/concat,
  four export profiles (YouTube, Shorts, LinkedIn, X).
- **Clapper.Mcp**: MCP stdio server (JSON-RPC 2.0) with 18 tools — read, propose, dispose, export — and protocol
  negotiation across MCP 2025-06-18 / 2025-03-26 / 2024-11-05.
- **Clapper.Cli**: `clapper new | list | info | demo | rough-cut | export | transcribe | log | mcp`.
- **`clapper demo`**: synthesizes a take, rough-cuts it, accepts, and exports a real MP4 — the whole loop in
  ~30 seconds, no camera required.
- **Local transcription**: `WhisperTranscriptParser` + `clapper transcribe` wiring for whisper.cpp.
- **Documentation**: README, architecture, 12 ADRs, 20 use cases mapped to tests, agent guide, getting-started,
  privacy, event-log and MCP-tools references.
- **CI**: build + test on Ubuntu and Windows, CodeQL, dependabot, release workflow.
- 100 tests (78 core, 17 MCP, 5 CLI end-to-end incl. a real ffmpeg render).

### Notes
- The Windows desktop app (WPF capture + review UI) is in active development; see the
  [README status table](README.md#what-works-today) and [ADR-0012](docs/adr/0012-screen-capture-approach.md).

[Unreleased]: https://github.com/patbaumgartner/clapper-windows/compare/v0.3.0...HEAD
[0.3.0]: https://github.com/patbaumgartner/clapper-windows/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/patbaumgartner/clapper-windows/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/patbaumgartner/clapper-windows/releases/tag/v0.1.0
