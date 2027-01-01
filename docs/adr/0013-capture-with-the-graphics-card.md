# ADR-0013: Record the screen with the graphics card

- **Status:** Accepted
- **Date:** 2026-12-31

## Context

[ADR-0012](0012-screen-capture-approach.md) chose `gdigrab` because it works everywhere. On a 3840 × 2400 laptop it recorded about **6 frames per second**.
High-resolution screens are common among the people Clapper is for.

Measured there with ffmpeg 9.1, 5 to 8 seconds each, asking for 30 frames per second:

| Capture | Encoder | Frames per second |
|---|---|---|
| `gdigrab` | libx264 veryfast | 6 |
| `gdigrab` | Intel hardware | 6 |
| `ddagrab` | libx264 ultrafast | 25 |
| `ddagrab` | Media Foundation, hardware | 28 in the short test, 30 in a recording |
| `gfxcapture` | Media Foundation, hardware | 30, but see below |

## Decision

1. **`ddagrab` (desktop duplication) with the hardware encoder of Media Foundation** (`h264_mf`). The picture never leaves the graphics card, and it works
   with Intel, AMD and NVIDIA alike.
2. **Try it before relying on it.** Drivers, ffmpeg builds and laptops with two graphics cards differ, so `CaptureProbe` sends five frames through the real
   command. If that fails it tries `ddagrab` with libx264, then falls back to `gdigrab`. The result is remembered while Clapper runs.
3. **Not `gfxcapture`** (Windows.Graphics.Capture). It delivers no frames while the picture stands still: talking over a slide would give a video that ends early.
4. **A window is recorded as a part of its monitor.** `gdigrab` can read a single window, but browsers, Office and most other programs paint with the graphics card, and
   the result was a black video, or what was behind the window. So Clapper finds the window, brings it to the front and records its place on the screen (`WindowFinder`). If
   the window is moved or covered, the recording shows that.
5. **No recording without a picture.** Once, ffmpeg ran to the end in front of a slideshow and recorded nothing. The start now waits for the first picture, and tries the next
   slower way if none arrives.
6. **One monitor by default.** "The desktop" means all monitors side by side in one very wide video.
7. **Label the colors by hand.** The encoder converts to BT.601 but claims full-range RGB, and the video looks washed out. The right labels were found
   with a color card on the screen. Exports convert to BT.709.

## Consequences

- Positive: full frame rate in 4K, and the processor stays free for what is being recorded.
- Positive: old ffmpeg versions and unusual machines still work, just slower. `clapper doctor` says which way is used.
- Negative: the first recording starts up to a second later because of the probe.
- Negative: monitors on a second graphics card use the slow way.
- Negative: hardware encoding makes larger files than libx264 at the same quality. The export is encoded again anyway.
