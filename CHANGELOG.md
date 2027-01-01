# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.6.0] - 2027-01-01

A handout for your students, and a Clapper that learns your words.

### Added

- **A handout for your students.** A PDF with every slide and what you said to it, without what you cut. Areas you hid stay hidden. A4 with
  three slides a page, your words beside them, and lines for notes. Tick **Handout (PDF)** when you export. Also `clapper handout`, and `write_handout` for agents (30 tools now).
- **Clapper learns your words.** Names and terms you correct in the text are remembered for the project, and the next take is heard right. Or enter them
  before, above **Turn speech into text**. Also `clapper words`, and `words` in the `transcribe` tool for agents.
- Listening to a take and looking for slides show how far they are.

## [0.5.0] - 2027-01-01

Speak your own language, correct what was misheard, and get a chapter for every slide.

### Added

- **Correct what was misheard.** Double-click a sentence in **Text**, or press F2, and type what you really said. Every word keeps its time, so cuts stay and
  captions stay in step. When the same word is wrong elsewhere, Clapper offers to correct it everywhere. Also `clapper correct`, and `correct_transcript`
  for agents (29 tools now).
- **A chapter for every slide.** **Chapters from slides** looks through the recording and suggests a chapter for each new slide, named after its title. Points
  that appear one by one do not count as new slides, and slides you only passed are left out. Titles are read by the text recognition of Windows, on your PC;
  on Linux and macOS the slides are numbered. Also `clapper slides`, and `find_slides` for agents.
- **Choose the language you speak.** It is still detected; when that goes wrong, pick it above **Turn speech into text**, or click the language under the text
  to listen again. `--language` also takes `de-CH` or `German`.

### Fixed

- **Languages other than English.** German lost the word "um" ("um zehn Uhr") and Portuguese "um" and "em", because they are filler sounds in English. Each
  language now has its own list. Words that are doubled on purpose ("die, die die Prüfung schreiben", "nous nous") stay.
- Chinese, Japanese and Thai, which have no spaces between words, came out as one word per sentence. Words, sentences, cuts and captions now work there too.
- Sentences also end at 。！？ ؟ and ।, and "3." does not end one in any language that writes ordinals like this.
- Titles in Chinese, Japanese, Korean, Thai and Hindi get a font that has the letters.
- A speech model that only knows English is no longer used for another language.

## [0.4.0] - 2027-01-01

Made for lectures that are recorded instead of given live.

### Added

- **Move yourself around in the video.** Drag your camera anywhere in the player, make it larger or smaller, full screen or hide it. It counts from the
  playhead on, you glide from place to place, and the export shows exactly that. Also `clapper camera`, and `propose_camera` for agents.
- **Edit by reading.** The new **Text** view shows what you said, sentence by sentence. Cut whole sentences and bring them back; filler words that are cut are
  struck out. Also `clapper sentences` and `clapper cut`, and `get_sentences` and `propose_sentence_cuts` for agents (27 tools).
- More filler words, among them the German "ehm" and "hm".

### Changed

- The icon and the accent color are cyan now.
- The namespaces start with `PatBaumgartner.Clapper`. Programs and commands keep their names.

### Fixed

- After an edit the player jumped back to the beginning and could stay black.

## [0.3.0] - 2027-01-01

### Added

- **A new desktop app.** A player shows the take the way the finished video will look, with cuts, speed-ups, zooms, titles and your camera. Below it a
  timeline with one color per kind of edit, beside it suggestions you accept or keep as is. Add your own edits, drop videos into the window, watch an
  agent's suggestions arrive. Light and dark, following Windows.
- **Recording** of a monitor, all of them or one window, with microphone and camera. It is written in pieces, so a crash costs 15 minutes at most.
  Also with `clapper record`. Or import videos you have with `clapper add`.
- **An installer for Windows** that needs no administrator rights and also fetches ffmpeg and speech to text.
- **The app says what is missing** when it starts, and installs it with one click. `clapper setup` does the same on the command line, on Linux too.
- **Slides** in PowerPoint and in the browser (Marp), tested with both.
- **Edits you can move.** Drag the edges of an edit or the dot of a chapter, take anything back with Ctrl+Z, review with Enter and Delete.
- **A small recording control** that stays on top and is left out of the video: chapters, slips, stop, each with a shortcut.
- **Full frame rate on large screens.** The graphics card records and encodes; a 3840 × 2400 screen went from about 6 to 30 frames per second.
- **The sound of your PC** in the recording, without a virtual cable: "Record the sound of this PC" or `--system-sound`. Also on Linux.
- **Chapters** in the exported file and as text for YouTube, and **titles** in the colors of your brand.
- **Captions** as SRT or VTT, or in the picture, in step with the edits.
- **Your camera** as a round bubble in a corner, cut together with the screen.
- **Smooth zooms**, and suggestions for them where you click, if you switch that on.
- **Several takes in one video**, each with its own edits: **All takes, in order** in the app, `export --all-takes` or `--takes` on the command line,
  `takeIds` for agents. Takes without sound or with another size fit in, chapters and captions move along.
- **Cleaner sound** (`--clean-voice`), a **soft background** for vertical videos, a **logo** and **GIF** export.
- **The front window and key counts** are logged while recording on Windows. Never which keys.
- **Shell hooks for bash and zsh**, for WSL and Git Bash too, and a **VS Code extension** that logs file and line. Their events join a recording by themselves.
- **Recovery** of recordings that were interrupted, at the next start or with `clapper recover`.
- Command line: `doctor`, `devices`, `captions`, `recover`, `delete`, `accept --all` and several ids at once, `--monitor`, export progress and Ctrl+C.
- Agents: `get_frame` returns the image; new `create_project`, `import_video`, `transcribe`, `get_captions`, `log_event` and `propose_title` (24 tools).
- Recording on Linux with X11. Downloads for Windows and Linux on ARM64 and for Intel Macs, with checksums and attestations.
- A **snapshot** release that is rebuilt with every change on `main`.
- A new icon.

### Changed

- Only the main monitor is recorded unless you choose otherwise; `--monitor all` brings back the old behavior.
- `accept` prints one line per edit. Unknown option values are errors.
- Whisper detects the language unless you pass `--language`, and the largest installed model is used unless you pass `--model`.
- A command line can also find ffmpeg in the usual install folders. `CLAPPER_FFMPEG`, `CLAPPER_FFPROBE` and `CLAPPER_WHISPER` name others.

### Fixed

- **Titles made every export on Windows fail.** So did hiding an area lower than about 40 pixels.
- **When two areas were hidden at the same time, only the first one was.** Hidden areas are now replaced by a few averaged colors.
- **Secrets that were not masked:** `GITHUB_TOKEN=…`, `--password …`, `curl -u …`, quoted values with spaces, and many vendors' tokens.
- **The PowerShell hook never logged anything usable:** its lines were not valid JSON, and it logged the end of a command as its start and every failed cmdlet as a success.
- **Exports of some mono recordings never finished** with ffmpeg 9, and recording with a mono microphone could hang the same way. Mono sound is now
  exported at 128 kbit/s and recorded at 160 instead of 192.
- **`--window` recorded a black picture** for browsers, PowerPoint and most other programs. It now works for all of them, at full frame rate, and part of the title is enough.
- A recording that receives no picture is noticed at the start and switches to another way of capturing, instead of ending empty.
- The rough cut of a second take overwrote the suggestions of the first, accepted ones included.
- A take was lost when you selected another project before pressing Stop. The timer in the app stood still, and takes over a minute showed the wrong length.
- `--language` was not passed on to whisper, pauses inside a sentence were not found, and pause cuts could clip the last word.
- Several hundred cuts exceeded the command line limit of Windows. Cutting everything exported the whole take.
- **The voice could be up to two seconds ahead of the picture**, because the microphone started later than the screen.
- Microphones and cameras with umlauts in their names could not be used.
- ffmpeg could swallow requests to the MCP server. Ids from agents could point outside the project folder.
- Every export had a chapter named "Start", even without chapters. Chapter titles with `=`, `;` or `#` were cut off.

## [0.1.0] - 2026-12-28

### Added
- **Clapper.Core**: platform-independent domain model (Project, TakeMeta, Transcript, EventRecord, EditProposal,
  BrandKit, ExportProfile), file-based `ProjectStore` with atomic writes, and `ProjectStats`.
- **Event log** with append-only JSONL storage and `SecretMasker` that redacts API keys, tokens, passwords and
  connection strings before anything reaches disk.
- **Rough-cut engine**: filler words, pauses, dead air, restarts (do-over + tail-repeat patterns), doubled words,
  flagged retakes, and build/test speed-ups ("sped up, not cut") — all as reviewable proposals.
- **Timeline compiler**: interval-based resolution of overlapping cuts, speed-ups, zooms and blurs into render
  segments.
- **ffmpeg export pipeline**: pure command builder + thin exporter; trim/retime/atempo/crop/boxblur/concat,
  four export profiles (YouTube, Shorts, LinkedIn, X).
- **Clapper.Mcp**: MCP stdio server (JSON-RPC 2.0) with 18 tools — read, propose, dispose, export — and protocol
  negotiation across MCP 2025-06-18 / 2025-03-26 / 2024-11-05.
- **Clapper.Cli**: `clapper new | list | info | demo | rough-cut | export | transcribe | log | mcp`.
- **`clapper demo`**: synthesizes a take, rough-cuts it, accepts, and exports a real MP4 — the whole loop in
  ~30 seconds, no camera required.
- **Local transcription**: `WhisperTranscriptParser` + `clapper transcribe` wiring for whisper.cpp.
- **Documentation**: README, architecture, 12 ADRs, 20 use cases mapped to tests, agent guide, getting-started,
  privacy, event-log and MCP-tools references.
- **CI**: build + test on Ubuntu and Windows, CodeQL, dependabot, release workflow.
- 100 tests (78 core, 17 MCP, 5 CLI end-to-end incl. a real ffmpeg render).

### Notes
- The Windows desktop app (WPF capture + review UI) is in active development; see the
  [README status table](README.md#what-works-today) and [ADR-0012](docs/adr/0012-screen-capture-approach.md).

[Unreleased]: https://github.com/patbaumgartner/clapper-windows/compare/v0.6.0...HEAD
[0.6.0]: https://github.com/patbaumgartner/clapper-windows/compare/v0.5.0...v0.6.0
[0.5.0]: https://github.com/patbaumgartner/clapper-windows/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/patbaumgartner/clapper-windows/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/patbaumgartner/clapper-windows/compare/v0.1.0...v0.3.0
[0.1.0]: https://github.com/patbaumgartner/clapper-windows/releases/tag/v0.1.0
