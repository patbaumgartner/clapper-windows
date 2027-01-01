# ADR-0003: Local-first, no cloud, no telemetry

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

Clapper records screens, voices and code. That is exactly the kind of data that must not leak. Wrap's pitch
includes "nothing leaves your Mac"; for a Windows tool aimed at developers who record real work (with real
credentials on screen), privacy is not a feature — it is the product's spine.

## Decision

1. **No cloud services.** No upload, no sync, no account, no license server.
2. **No telemetry, no analytics, no crash reporting** that phones home. Ever.
3. **All processing local:** rendering (ffmpeg), transcription (whisper.cpp), editing (the core engine).
4. **Agents are local too:** the MCP server runs on stdio on the user's machine; the agent it serves (Claude Code,
   Codex, Cursor) may itself be cloud-based — that is the *user's* choice and their agent's privacy model, but
   Clapper adds no network calls of its own. (Since 0.3.0 it can download its tools when asked, see [ADR-0018](0018-setup-and-installer.md).)
5. **The project store is plain files** (ADR-0004): a user can back up, version, or delete everything by copying
   or removing one folder.

## Consequences

- Positive: trivially auditable privacy story; no GDPR/Data-residency surface; works offline.
- Positive: no infrastructure costs, no outage risk, nothing to shut down.
- Negative: no cross-device sync of projects (users can sync the folder with their own tools — OneDrive etc.).
- Negative: transcription quality depends on locally runnable models (whisper.cpp handles this well).