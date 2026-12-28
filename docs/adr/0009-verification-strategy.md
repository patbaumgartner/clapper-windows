# ADR-0009: Verification strategy — testable core on every OS, Windows-only code behind interfaces

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

This project is built substantially with coding agents. Agent-written code is only as good as its gates. The
hard part: the desktop app is Windows-only, but the development machine (and much of the CI) is not.

## Decision

1. **The core is platform-independent by construction.** `Clapper.Core`, `Clapper.Mcp` and `Clapper.Cli` target
   plain `net10.0` and run — and are tested — on Linux, macOS and Windows alike. All 100 tests today run
   anywhere.
2. **Windows-only code lives behind interfaces.** Capture, preflight and the WPF shell depend on core
   abstractions (`IProcessRunner`, the project store, the export pipeline). The WPF project
   (`net10.0-windows`) is isolated in its own assembly and is compiled by CI on `windows-latest`.
3. **ViewModels stay platform-free.** The app follows MVVM with ViewModels in `net10.0` assemblies where possible,
   so UI logic is unit-testable on any OS; only XAML/views are Windows-bound.
4. **Warnings fail the build.** `TreatWarningsAsErrors` plus `AnalysisLevel=latest-recommended`; the few
   stylistic rules that conflict with deliberate choices (CA1859 interface types, CA1707 test naming) are
   suppressed in `.editorconfig` **with a written reason**, never silently.
5. **End-to-end proof, not just unit tests.** The CLI test suite runs the real `demo` pipeline: synthesize video
   with ffmpeg, rough-cut it, accept, export, and verify the MP4's duration and the masked secret on disk.
   Skipped gracefully when ffmpeg is absent.
6. **CI runs the same gates on both OSes** (`.github/workflows/ci.yml`): build + test on `ubuntu-latest` and
   `windows-latest`, plus CodeQL and dependency review.

## Consequences

- Positive: an agent can prove its work on any machine; "it compiles on Windows" is checked continuously, not hoped.
- Positive: real ffmpeg renders in CI mean filter-graph regressions fail loudly.
- Negative: WPF *runtime* behavior (capture, XAML rendering) cannot be verified off-Windows — mitigated by
  keeping that surface thin and interface-driven, and by manual test passes documented in the release checklist.