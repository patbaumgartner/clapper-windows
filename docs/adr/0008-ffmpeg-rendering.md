# ADR-0008: Rendering via ffmpeg segments, not a custom pipeline

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

The editor must turn accepted edits into an MP4: cuts (remove ranges), speed-ups (play faster, audio included),
zooms (crop to a region), blurs (mask a region), at 4 target resolutions. Options: build a video pipeline
(MediaFoundation/Skia), shell out to ffmpeg, or hybrid.

## Decision

1. **The timeline compiler is pure interval arithmetic.** Edit boundaries split the take into atomic intervals;
   each interval looks up which edits apply (cut → drop, speed-up → rate, zoom/blur → region). Overlapping edits
   therefore cannot corrupt the plan. Output: an ordered list of `RenderSegment`s.
2. **Each segment becomes an ffmpeg filter chain**, and segments are concatenated:
   - video: `trim` → `setpts` (÷ speed) → optional `split/crop/boxblur/overlay` (blur) → optional `crop` (zoom)
     → `scale/pad` to the profile (letterboxed when aspect ratios differ) → `fps=30`
   - audio: `atrim` → `asetpts` → `atempo` (speed)
   - `concat=n=<segments>:v=1:a=1` with **interleaved** inputs (`[v0][a0][v1][a1]…`) — the order ffmpeg requires.
3. **`FfmpegCommandBuilder` is a pure function** returning an argument list; a thin `FfmpegExporter` runs it via
   an injectable `IProcessRunner`. Unit tests assert the filter graph; integration tests render real MP4s and
   verify duration with ffprobe.
4. **Encoding defaults:** libx264, CRF 20, preset medium, yuv420p, AAC 192k, `+faststart` — good quality/size
   for tutorials, universally playable.

## Consequences

- Positive: no video-engine code to maintain or debug; every ffmpeg fix is a user fix.
- Positive: the whole render plan is inspectable — users (and agents) can see exactly what will happen.
- Negative: ffmpeg must be installed (documented, checked at startup with a friendly error).
- Negative: per-frame effects beyond crop/blur (animated zooms, motion graphics) need more filter complexity —
  acceptable for v1; Wrap's "fluid zooms" are a later refinement (roadmap).
- Known limitation: cuts snap to transcript word boundaries; ffmpeg's frame-accurate trim handles the rest.