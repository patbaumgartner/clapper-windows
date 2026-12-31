# ADR-0009: Verification strategy — testable core on every OS, Windows-only code behind interfaces

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

This project is built substantially with coding agents. Agent-written code is only as good as its gates. The
hard part: the desktop app is Windows-only, but the development machine (and much of the CI) is not.

## Decision

1. **The core is platform-independent by construction.** `Clapper.Core`, `Clapper.Mcp` and `Clapper.Cli` target
   plain `net10.0` and run — and are tested — on Linux, macOS and Windows alike.
2. **Windows-only code lives behind interfaces.** Capture, preflight and the WPF shell depend on core
   abstractions (`IProcessRunner`, the project store, the export pipeline). The WPF project
   (`net10.0-windows`) is isolated in its own assembly and is compiled by CI on `windows-latest`.
3. **View models know no window.** They reach dialogs, the clipboard and the folder view through `IShell`, so the app is tested without
   a window: `Clapper.App.Tests` records, reviews and exports for real. It needs Windows and is only compiled elsewhere.
4. **Warnings fail the build.** `TreatWarningsAsErrors` plus `AnalysisLevel=latest-recommended`; the few
   stylistic rules that conflict with deliberate choices (CA1859 interface types, CA1707 test naming) are
   suppressed in `.editorconfig` **with a written reason**, never silently.
5. **End-to-end proof, not just unit tests.** The CLI test suite runs the real `demo` pipeline: synthesize video
   with ffmpeg, rough-cut it, accept, export, and verify the MP4's duration and the masked secret on disk.
   Skipped gracefully when ffmpeg is absent.
6. **CI runs the same gates on Windows, Linux and macOS**, plus CodeQL and the tests of the shell hooks and the VS Code extension.

## Consequences

- Positive: an agent can prove its work on any machine; "it compiles on Windows" is checked continuously, not hoped.
- Positive: real ffmpeg renders in CI mean filter-graph regressions fail loudly.
- Negative: the look of the app and the real capture of a screen are checked by hand on a Windows PC.

## Amended in 0.3.0

**A test that compares an ffmpeg command with the expected text proves nothing about ffmpeg.** Such tests were green while every title
export on Windows failed. `ExportRenderTests` therefore renders small videos and checks pixels, lengths and colors, and CI fails if ffmpeg is
missing instead of skipping them. The first macOS run found that Homebrew's default ffmpeg cannot draw text.
