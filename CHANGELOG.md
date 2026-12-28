# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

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

[Unreleased]: https://github.com/patbaumgartner/clapper-windows/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/patbaumgartner/clapper-windows/releases/tag/v0.1.0