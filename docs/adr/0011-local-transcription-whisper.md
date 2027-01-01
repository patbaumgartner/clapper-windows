# ADR-0011: Local transcription via whisper.cpp, pluggable behind an interface

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

Rough cut needs a word-timed transcript. On Windows the options are:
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
- Negative: installing whisper.cpp takes a few manual steps.

## Amended in 0.3.0

A run with the real whisper.cpp on a voice with known pauses showed three problems that made-up data had hidden:

- **Word times come from whisper's tokens now** (`-ojf`). Spreading a segment's time over its words hid every pause inside a sentence.
- **Word times are corrected against ffmpeg's silence detection** (`SpeechAligner`). Whisper ended the last word before a pause up to half a
  second early, and the cut would have clipped it. It also puts several words at one instant after a pause; they share the time now.
- **A false start counts even if whisper puts a period behind it**, as long as the next sentence repeats all of it.

The language is passed on to whisper and detected by default. Before, `--language de` only labeled the result and whisper listened for English.
Without `--model`, the largest installed model is used.

`clapper setup whisper`, the app and the installer fetch whisper.cpp and a model, see [ADR-0018](0018-setup-and-installer.md).

## Amended in 0.5.0

Real speech in German, French, Portuguese, Russian, Japanese, Chinese, Korean, Hindi and Arabic showed that whisper was not the limit, but what
Clapper did with its words:

- **Filler words belong to a language** (`SpeechHabits`). "um" is a sound in English, a word in German and Portuguese. An unknown language only loses sounds
  that are a word nowhere.
- **Scripts without spaces** (`Writing`): every token of whisper is a word of its own there. Whisper's tokens are bytes and can split a character, so its
  output is read as bytes and decoded once a word is complete.
- **The language can be chosen in the app**, because detection only hears the first half minute.
