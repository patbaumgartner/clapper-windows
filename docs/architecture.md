# Architecture

```
  Clapper.App            Clapper.Cli            your agent
  WPF desktop app        clapper                    │ MCP over stdio
      │                      │                 Clapper.Mcp
      └──────────────────────┴──────────┬───────────┘
                                   Clapper.Core
              Recording · Transcription · Editing · Export · Storage
                                        │
                        ffmpeg · ffprobe · whisper.cpp
```

All three surfaces are thin. What one can do, the others do in the same way, because the work happens in `Clapper.Core`.
Core, MCP and CLI are plain `net10.0` without third-party packages and run on Windows, Linux and macOS. The app needs Windows.

## From recording to video

```
screen, mic, camera ──► ffmpeg ──► chunks ──► video.mp4, camera.mp4
clicks, keys, windows ─► ActivityLogger ─┐
shell, editor ─► staging ─► EventIngest ─┴─► SecretMasker ──► events.jsonl
video.mp4 ──► whisper.cpp ──► SpeechAligner ──► transcript.json

transcript + events ──► RoughCutEngine ──► proposals ──► you ──► plan.json
plan.json ──► TimelineCompiler ──► RenderSegment[] ──► FfmpegCommandBuilder ──► ffmpeg ──► exports/
                                        └──────────► the preview in the app
```

The preview and the export start from the same `RenderSegment` list and the same formulas for zooms (`ZoomWindow`) and the camera (`CameraTrack`), so what you see is what you get.

## Where to look

| Part | Job |
|---|---|
| `Storage/ProjectStore` | All files of a project. Atomic writes, checked ids, tolerant reads. `plan.json` is always derived from the proposals |
| `Storage/EventIngest`, `TakeImporter` | Events from outside; videos from outside |
| `Recording/RecordingService` | A recording from start to saved take, and recovery after a crash |
| `Recording/CaptureProbe`, `RecordingCommandBuilder` | Finds the fastest way to read the screen; builds the ffmpeg command |
| `Recording/SystemSoundRecorder`, `SoundTrackWriter` | What the PC plays (Windows), and keeping it in step with the picture |
| `Recording/ActivityLogger` | Front window, key counts, clicks (Windows) |
| `Transcription/*` | Runs whisper, reads its output, corrects word times against the real silences |
| `Editing/CameraTrack`, `CameraMoves` | Where the camera is at each moment of the finished video, and how placing it becomes edits |
| `Editing/Sentences` | The transcript as sentences; cutting them and bringing them back |
| `Editing/Corrections` | New text for misheard words, with the times of the old ones |
| `Editing/SpeechHabits`, `Domain/Writing` | What differs between languages: filler words, sentence ends, scripts without spaces |
| `Slides/SlideDetector`, `SlideChapters` | Where a new slide appears, and a chapter suggestion for each |
| `Editing/RoughCutEngine` | Transcript and events in, suggestions out. A pure function |
| `Editing/TimelineCompiler` | Accepted edits in, segments out. A pure function |
| `Export/FfmpegCommandBuilder`, `CaptionBuilder` | Segments in, ffmpeg arguments and captions out. Pure functions |
| `Export/Handout`, `HandoutService`, `PdfPrinter` | Sentences sorted to their slides, the page with the pictures, and the PDF |
| `Export/FfmpegExporter`, `ExportService` | Run it, report progress, clean up |
| `Logging/SecretMasker` | The only place that masks. The shell hooks mirror its rules |
| `Runtime/*` | Finds tools and runs processes |
| `Setup/*` | Downloads ffmpeg, whisper.cpp and a model when asked. The only network code |
| `installer/` | The Windows installer. Runs `clapper setup` |
| `Clapper.App/ViewModels` | What the app does, without any window |
| `Clapper.App/Views`, `Controls`, `Themes` | How it looks |

## Rules

1. **Logic is pure, side effects sit at the edge.** The engines take data and return data, so they can be tested without a screen or a video.
2. **Nothing changes the video without a decision** by the user ([ADR-0007](adr/0007-proposal-approval-model.md)).
3. **No network code** ([ADR-0003](adr/0003-local-first.md)).
4. **ffmpeg decides whether a command is right.** Tests render with the real one and look at the pixels; comparing strings let broken
   commands pass before ([ADR-0009](adr/0009-verification-strategy.md)).

The reasons behind the larger choices are in the [decision records](adr).
