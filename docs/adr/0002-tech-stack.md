# ADR-0002: Tech stack — .NET 10, C#, WPF, ffmpeg

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

The app needs: native Windows screen/camera/mic capture, a desktop UI, video rendering, local speech-to-text,
and an MCP server for agent integration. The project is maintained largely with coding agents, so the stack must
be one where agents are productive and where "done" can be verified by machines (tests, builds), not just taste.

## Decision

1. **.NET 10 / C#** for everything: core, MCP server, CLI, and the (future) desktop app.
   - One language across the whole stack; one build system (`dotnet build`); one test runner.
   - First-class Windows integration (WPF, WinRT interop, WASAPI via Windows SDK APIs).
   - Strong analyzers with `TreatWarningsAsErrors` give agent-written code a hard quality gate.
2. **WPF** for the desktop UI (not WinUI 3, not Avalonia):
   - Mature, stable, best-documented; WinUI 3 tooling is still rough for agent-driven development.
   - Native Windows look and feel — this is a Windows product.
   - MVVM discipline keeps ViewModels platform-free and testable on any OS; only XAML/views are Windows-only.
3. **ffmpeg/ffprobe** for all video work (rendering, probing, frame extraction):
   - Battle-tested, present on every platform, does trim/speed/crop/blur/concat correctly.
   - Writing a custom video pipeline would be months of work for zero user value.
   - The user installs ffmpeg once (documented); the app locates it on PATH.
4. **System.Text.Json only** — no third-party runtime dependencies in the core. Fewer moving parts, fewer
   supply-chain risks, faster CI.
5. **No MCP SDK dependency** — the server speaks JSON-RPC 2.0 over stdio directly (see ADR-0006).

## Consequences

- Positive: a single skill set covers the whole codebase; CI can verify core logic on Linux runners too.
- Positive: ffmpeg's ubiquity means exports work identically for every user and in tests.
- Negative: WPF cannot run or be tested on Linux CI — mitigated by keeping ViewModels in platform-free assemblies
  and by building the WPF project on `windows-latest` in CI (ADR-0009).
- Negative: users must install ffmpeg separately — mitigated by clear docs and a friendly error when it is missing.