# Use cases

Every use case below is either **implemented** (with the test that proves it — run `dotnet test Clapper.slnx`)
or clearly marked **planned** with the work it needs. No use case is claimed without evidence.

Legend: ✅ implemented + tested · 🚧 planned

---

## Recording

### UC-01 ✅ Record screen + camera + mic on Windows
`clapper record` and the desktop app capture screen (gdigrab, whole desktop or one window), mic and camera via
ffmpeg, write 15-minute crash-safe chunks, and finalize to MP4 (ADR-0012).
**Proven by:** `RecordingCommandBuilderTests` (chunking, GOP pinning, device inputs, test pattern) and
`CliEndToEndTests.Record_test_pattern_creates_a_real_take` + `Crash_recovery_produces_a_complete_video`
(real ffmpeg runs, verified with ffprobe).

### UC-02 ✅ The event log records what happened, with secrets masked
Command lines with exit codes and durations, focus changes, typing/click *counts*, markers and notes are stored
as JSONL. Every free-text field passes through the secret masker before disk.
**Proven by:** `SecretMaskerTests` (token shapes, key=value, URL auth, connection strings, prose left alone),
`ProjectStoreTests.Secrets_never_reach_the_event_log_on_disk`,
`CliEndToEndTests.Log_masks_secrets_before_they_reach_disk`,
`McpServerTests.Secrets_in_command_events_are_masked_before_they_reach_disk`,
and the demo pipeline (`Demo_runs_the_whole_pipeline_and_produces_a_real_mp4` asserts `sk-demo-` never hits disk).

### UC-03 ✅ Events can be appended from anywhere (CLI)
`clapper log <project> --take <id> --kind command --command "…" --exit 0` — for shell hooks, scripts and manual
logging.
**Proven by:** `CliEndToEndTests.Log_masks_secrets_before_they_reach_disk`.

### UC-04 ✅ Shell integration: PowerShell hook logs commands automatically
`tools/shell/Clapper.Shell.psm1` wraps the prompt to emit command start/end + exit code into the active take's
event log.
**Proven by:** shipped module with its own README; the event format it writes is covered by
`CliEndToEndTests.Log_masks_secrets_before_they_reach_disk`.

### UC-05 🚧 Editor integration: file + line focus events (VS Code extension)
A small extension reports the active file/line so rough cut can place coding zooms precisely.
**Needs:** VS Code extension writing to the event log (or a local socket the app reads).

---

## Transcription

### UC-06 ✅ Local transcription with whisper.cpp
`clapper transcribe <project> --take <id>` extracts 16 kHz mono audio, runs whisper-cli, parses its JSON into a
word-timed transcript. Model location and download are documented; nothing is uploaded.
**Proven by:** `WhisperTranscriptParserTests` (offsets, timestamp fallback, empty segments, monotonic timings).
The binary invocation is wired in `CliApp.Transcribe` and requires a local whisper install to run end-to-end.

---

## Editing

### UC-07 ✅ Rough cut: fillers, pauses, dead air, restarts, doubled words
One pass over transcript + event log produces reviewable proposals: filler words cut (without swallowing
neighbours), pauses trimmed with air kept on both sides, dead air removed, restarts detected (do-over pattern +
tail-repeat pattern), "the the" doubles cut, head/tail dead air trimmed.
**Proven by:** `RoughCutEngineTests` — 18 tests including overlap resolution, clamping, stable ids, and
option toggles (`RemoveFillers=false` keeps fillers; short pauses are left alone).

### UC-08 ✅ Builds and tests are sped up, not cut
When a command event (≥ 3 s default) covers a silence, the engine proposes a 4x speed-up for the command window
instead of a cut — viewers still see the build finish. Silence *around* the build is still cut as dead air.
**Proven by:** `RoughCutEngineTests.Build_run_is_sped_up_instead_of_cut`,
`Short_command_is_not_sped_up`, and the demo (`rc-003 SpeedUp "./mvnw test" … sped up 4x`).

### UC-09 ✅ Flagged retakes become cuts
`flag_retake` (MCP) / marker events with `retake` + start/end produce a cut proposal for the flagged range.
**Proven by:** `RoughCutEngineTests.Flagged_retake_markers_produce_a_cut`,
`McpServerTests.Flag_retake_writes_marker_events`.

### UC-10 ✅ Agents propose edits; users dispose
`propose_cut`, `propose_speed_up`, `propose_zoom`, `propose_blur`, `propose_chapter` create proposals
(`proposedBy: agent`); `accept_proposal` / `reject_proposal` move them; `plan.json` mirrors accepted edits only.
Argument validation returns readable tool errors.
**Proven by:** `McpServerTests.Propose_cut_validates_and_stores`,
`Propose_cut_with_end_before_start_fails_as_tool_error`, `Rough_cut_then_accept_then_stats_tells_a_consistent_story`,
`ProjectStoreTests.Proposal_lifecycle_keeps_plan_in_sync`, `Plan_is_ordered_by_take_then_time`.

### UC-11 ✅ Timeline compiles overlapping edits correctly
Cuts, speed-ups, zooms and blurs resolve by interval arithmetic: atomic intervals between every edit boundary,
each looking up its edits. Rejected/proposed edits and other takes' edits are ignored; adjacent identical
segments merge.
**Proven by:** `TimelineCompilerTests` — 12 tests including `Overlapping_cut_and_speedup_resolve_by_interval`.

### UC-12 ✅ Review UI with proposal list
The desktop app's review screen: every proposal with id, kind, range and reason, accept/reject/undo by name,
chapters previewed as copy-ready text.
**Proven by:** `Clapper.App` (`MainWindow.xaml` + `MainViewModel`), driving the same `ProjectStore` and
engines as the CLI/MCP; proposal lifecycle covered by `ProjectStoreTests` and CLI end-to-end tests.
Frame-accurate preview inside the app remains future work (frames are extractable today via
`clapper frame` / the exporter's probe).

---

## Export

### UC-13 ✅ Export for YouTube, Shorts, LinkedIn, X
`clapper export <project> --profile shorts` renders the accepted plan: trim/retime/speed per segment, crop for
zooms, boxblur overlays for blurs, letterboxed scale/pad to the target resolution, AAC audio, faststart MP4.
**Proven by:** `FfmpegCommandBuilderTests` (filter graph, even-pixel crops, profile scaling, no-audio path) and
the real render in `CliEndToEndTests.Demo_runs_the_whole_pipeline_and_produces_a_real_mp4`
(a 40 s take becomes a 14.3 s MP4, verified with ffprobe in the test run).

### UC-14 ✅ Remixes: Shorts/LinkedIn/X clips from one project
One master edit, every remix inherits fixes: `clapper export --profiles youtube,shorts` and the app's
"All profiles (remix)" checkbox render every profile from the same accepted plan in one pass.
**Proven by:** `CliEndToEndTests.Import_then_export_multiple_profiles_produces_all_files` (real renders
verified with ffprobe) and the shared `ExportService` used by CLI, MCP and app.

### UC-15 🚧 Courses: project per module, recorded in order
**Needs:** course metadata in project.json + UI; storage layout already supports multiple takes.

### UC-21 🚧 Frame-accurate preview in the review UI
Scrub the take and see each proposal on the frame it affects.
**Needs:** video preview control in `Clapper.App`; frames are already extractable (`clapper frame`).

---

## Agent integration

### UC-16 ✅ Any MCP client can drive Clapper over stdio
`clapper mcp` serves 20 tools with protocol negotiation (2025-06-18 / 2025-03-26 / 2024-11-05), instructions for
connecting agents, and tool errors as readable results.
**Proven by:** `McpServerTests` (22 tests: handshake, version fallback, tool list, call flow, error shapes,
notifications, ping, parse errors) **and** a live stdio session against the published binary
(initialize → tools/list → tools/call round-trip verified during development).

### UC-17 ✅ Agents see the project the user sees
Agents read transcripts, event logs, proposals and stats through the same `ProjectStore` the CLI and app use —
one source of truth, no sync.
**Proven by:** `McpServerTests.Rough_cut_then_accept_then_stats_tells_a_consistent_story`.

---

## Project management

### UC-18 ✅ Projects are plain files; create, list, inspect, delete
`clapper new/list/info`; the store is a folder tree (ADR-0004) with atomic writes and unique timestamped ids.
**Proven by:** `ProjectStoreTests` (14 tests) and `CliEndToEndTests.New_then_list_then_info_tells_the_story`.

### UC-19 ✅ Stats tell the story of saved time
Recorded seconds, proposal counts, cut seconds, speed-up savings, estimated saved time.
**Proven by:** `ProjectStoreTests.Stats_summarize_recorded_and_saved_time`, surfaced via `clapper info` and
`get_stats`.

### UC-20 ✅ A demo that proves the whole loop in 30 seconds
`clapper demo` synthesizes a 40 s take (ffmpeg test pattern + tone), a hand-crafted transcript (restart, filler,
build wait, dead-air tail) and an event log (with a secret that gets masked), rough-cuts it, accepts, and exports
a real 14.3 s MP4.
**Proven by:** `CliEndToEndTests.Demo_runs_the_whole_pipeline_and_produces_a_real_mp4`.

---

## Honesty note

This project is built substantially with coding agents. The rule here: **an agent's work counts when a test, a
build, or a rendered file counts it.** Everything marked ✅ above has that evidence in this repository today.