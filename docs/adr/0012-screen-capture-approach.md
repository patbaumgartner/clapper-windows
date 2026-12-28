# ADR-0012: Windows capture approach — Windows.Graphics.Capture + WASAPI + MediaCapture

- **Status:** Proposed (implementation in progress; this ADR records the chosen direction)
- **Date:** 2026-12-28

## Context

The desktop app must record screen (+ optionally a specific window), camera, and microphone, write crash-safe
files, and run preflight checks. This is Windows-only code; the rest of the system (ADR-0009) stays platform-free.

## Decision (direction)

1. **Screen: Windows.Graphics.Capture (WGC)** via WinRT interop.
   - Modern, GPU-accelerated, works on Windows 10 1903+, supports per-window and per-monitor capture, and
     handles DPI correctly. This is what OBS and modern recorders use.
   - Frames are delivered as `SoftwareBitmap`s; the recorder writes them to an encoder.
2. **Audio: WASAPI** for both microphone (capture endpoint) and, optionally, system audio (loopback).
3. **Camera: Windows.Media.Capture (MediaCapture)** for USB/webcam sources, composited or stored as a separate
   take file (v1 stores camera as its own file, like Wrap's separate camera video).
4. **Crash-safe takes:** the recorder writes in **15-minute chunks** to a container that survives an unclean
   shutdown (MATROSKA while recording, remuxed to MP4 on finalize), matching Wrap's "a crash leaves a usable
   file" rule. On next launch, the app offers to recover unfinished takes.
5. **Preflight before every take:** check mic level, camera frame delivery, and free disk; surface one clear
   line with one fix when something is wrong (the "never lose a take" rule).
6. **All capture code lives in `Clapper.App` (or a `Clapper.Capture` assembly) behind interfaces** defined in
   core, so the recording *state machine* (idle → preflight → recording → chunking → finalizing) is testable
   off-Windows even though the capture itself is not.

## Consequences

- Positive: native, performant, DPI-correct capture that matches what Windows users expect.
- Positive: the recording state machine is unit-tested via interfaces (ADR-0009).
- Negative: WinRT interop adds boilerplate and is only exercisable on Windows CI + manual runs.
- Negative: WGC has quirks (DRM-protected content is black, some overlays excluded) — documented, not fought.
- This ADR is **Proposed** until the capture path lands and is verified on a real Windows machine; it will be
  flipped to Accepted with the implementation.