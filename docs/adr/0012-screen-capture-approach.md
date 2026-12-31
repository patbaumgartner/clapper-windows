# ADR-0012: Windows capture approach — ffmpeg gdigrab + dshow, chunked MP4

- **Status:** Accepted (shipped in 0.2.0), screen capture superseded by [ADR-0013](0013-capture-with-the-graphics-card.md)
- **Date:** 2026-12-28 (direction), 2026-12-30 (revised to the shipped approach)

## Context

The desktop app (and now `clapper record`) must record screen (+ optionally a specific window), camera, and
microphone, write crash-safe files, and run preflight checks. This is Windows-only code; the rest of the system
(ADR-0009) stays platform-free.

The original direction (Windows.Graphics.Capture + WASAPI + MediaCapture interop) was proposed but not built.
What shipped is an ffmpeg-based pipeline — the same engine that already renders exports, so one binary serves
capture and render, and the command builder is pure and fully unit-tested.

## Decision

1. **Screen: ffmpeg `gdigrab`** (whole desktop by default, or a single window by title with `title=<name>`).
   - Zero native interop: ffmpeg already on PATH is the only dependency, the same one exports use.
   - 30 fps H.264 (CRF 23). Resolution follows the display; DPI handled by gdigrab.
2. **Audio: ffmpeg `dshow`** for the microphone (default device auto-resolved via `ffmpeg -list_devices`).
   Camera (if enabled) is recorded as a separate `camera.mp4` beside the take, never composited — v1 keeps the
   A-roll/B-roll editing option open.
3. **Crash-safe takes: the segment muxer writes 15-minute MP4 chunks** (`-f segment`), with the **GOP pinned to
   2× the frame rate (60 frames at 30 fps)** so every chunk boundary lands on a keyframe. A crash or killed
   process only ever loses the chunk being written — everything before it is on disk and finalizable. On
   finalize, chunks are joined losslessly with the concat demuxer (`-c copy`).
4. **`RecordingService` owns the lifecycle**: preflight (device resolution, ffmpeg probe), start, stop (graceful
   `q` to stdin, with timeout fallback), crash-recovery finalize (probes chunks, drops a truncated last chunk),
   and take creation. `KillRecording()` recovers a hung ffmpeg; chunks already on disk stay finalizable.
5. **Synthetic test pattern** (`lavfi testsrc2 + sine`, `-re` paced to real time) replaces the screen in tests
   and CI, so the entire record→finalize→take path is exercised with real ffmpeg, off-desktop.
6. **All capture code lives in `Clapper.Core/Recording/`** as a pure command builder + thin process runner —
   the lifecycle is unit-tested off-Windows (and the test-pattern path runs end-to-end anywhere ffmpeg runs).

## Consequences

- Positive: one ffmpeg dependency for capture *and* render; no WinRT interop boilerplate; command builder is
  pure and 100% unit-tested; recording works identically for the CLI (`clapper record`), the desktop app, and
  tests.
- Positive: crash safety is structural (keyframe-aligned chunks), not best-effort cleanup.
- Negative: gdigrab is GDI-based — DRM-protected content is black, and exclusive-fullscreen games may capture
  black. Documented, not fought; WGC remains the upgrade path if hardware cursors or HDR capture are needed.
- Negative: chunked H.264 + concat copy requires GOP pinning; fixed at the builder level.
- Windows.Graphics.Capture stays the documented upgrade path for per-monitor capture, HDR, and hardware cursors.
