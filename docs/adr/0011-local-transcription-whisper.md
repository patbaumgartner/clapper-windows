# ADR-0011: Local transcription via whisper.cpp, pluggable behind an interface

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

Rough cut needs a word-timed transcript. Wrap transcribes on-device. On Windows the options are:
Windows.Media.SpeechRecognition (built-in, but weak long-form accuracy and finicky), cloud APIs (rejected by
ADR-0003), or local whisper.

## Decision

1. **whisper.cpp is the reference engine.** It is local, accurate, multilingual (important: Swiss/German/English
   tutorials), and freely installable. Clapper ships the *integration*, not the binary: users install
   whisper.cpp and a model once (documented in `docs/getting-started.md`).
2. **The parser is a pure function** (`WhisperTranscriptParser`) over whisper's JSON output: segment offsets in
   milliseconds become word timings spread proportionally across each segment's words. Word-level timing is an
   approximation, documented as such; it is good enough for pause/filler/build detection.
3. **Transcription is behind `clapper transcribe`** and the same code path the future app uses. The engine choice
   is isolated so another local engine (e.g. faster-whisper, NPU-accelerated) can be added without touching the
   domain.
4. **Language is a parameter** (`--language`), defaulting to English; German fillers (äh, öhm, em) are already in
   the rough-cut filler list.

## Consequences

- Positive: fully local, high-quality, language-flexible transcription with no cloud dependency.
- Positive: the JSON parser is unit-tested against whisper's real output shape.
- Negative: a one-time model download (~150 MB for base) — documented, cached under `~/.clapper/models`.
- Negative: word timings are segment-spread approximations, not true word-level alignment. Accepted for v1;
  whisper.cpp's word-level timestamp output can be adopted later behind the same parser.