# Getting started

## What you need

| Requirement | Why | Mandatory? |
|---|---|---|
| Windows 10 (1903+) or 11, x64 | The desktop app and capture | Yes (for the app) |
| [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) | Build from source; run the CLI | Yes (for now) |
| [ffmpeg](https://ffmpeg.org/download.html) on PATH | Export/rendering, frame extraction, audio extraction | Yes, for export & demo |
| [whisper.cpp](https://github.com/ggerganov/whisper.cpp) + a model | Local transcription | Only for `transcribe` |

> **Tip:** the core, MCP server and CLI also run on Linux and macOS (that is how they are developed and tested).
> Only *recording* is Windows-specific.

## Build and test

```powershell
git clone https://github.com/patbaumgartner/clapper-windows.git
cd clapper-windows
dotnet build Clapper.slnx
dotnet test Clapper.slnx        # 100 tests, ~30 s (the demo test renders a real MP4)
```

## See the whole loop in 30 seconds

No camera, no mic, no recording needed — `demo` synthesizes a 40-second take with fillers, a restart, a build
wait and a secret in a command line, then rough-cuts, accepts and exports it for real:

```powershell
dotnet run --project src/Clapper.Cli -- demo
```

You get:

```
Rough cut proposed 4 edits:
  rc-001  Cut         0.0s–   3.0s  restart: "So today we..." is tried again right after
  rc-002  Cut         5.9s–   6.4s  filler word: "um"
  rc-003  SpeedUp    12.0s–  20.0s  "./mvnw test" ran for 8.0s — sped up 4x instead of cut
  rc-004  Cut        23.8s–  40.0s  dead air at the end: 16.4s
Accepted 4 edits — the 40s take became 14.3s (25.7s saved).
```

Open `…\exports\demo-rough-cut.mp4` and watch the speed-up. Then poke around the project folder — the event log,
the transcript, the proposals, the plan. It is all plain files ([ADR-0004](adr/0004-file-based-project-format.md)).

## Your first real recording (current state)

The Windows capture app is in development (see the [status table](../README.md#what-works-today)). Today you can
record with any tool (Xbox Game Bar `Win+G`, OBS, …) and bring the file into Clapper:

1. **Create a project and a take folder**, drop your video in, and tell Clapper about it:

   ```powershell
   clapper new "My tutorial"
   # note the project id printed, then:
   clapper log <projectId> --take <takeId> ...   # see below for takes
   ```

   Takes are created by the app for now; meanwhile you can create one through the store (the CLI will grow a
   `clapper take add` command — tracked as an issue).

2. **Log what happened** while you record (or afterwards from your shell history):

   ```powershell
   clapper log <projectId> --take <takeId> --kind command --command "./mvnw test" --duration-ms 19700 --exit 0
   clapper log <projectId> --take <takeId> --kind focus --app idea64 --window "OrderService.java" --file OrderService.java --line 44
   ```

   Secrets are masked automatically. Typing is counted, never recorded.

3. **Transcribe locally:**

   ```powershell
   clapper transcribe <projectId> --take <takeId> --language de
   ```

4. **Rough cut:**

   ```powershell
   clapper rough-cut <projectId> --take <takeId>
   ```

5. **Export:**

   ```powershell
   clapper export <projectId> --take <takeId> --profile youtube
   ```

## Transcription setup (whisper.cpp)

1. Install whisper.cpp and build it (https://github.com/ggerganov/whisper.cpp — `whisper-cli` is the binary).
2. Download a model, e.g. `ggml-base.bin` or `ggml-small.bin` from
   https://huggingface.co/ggerganov/whisper.cpp into `%USERPROFILE%\.clapper\models\`.
3. Run `clapper transcribe …`. Everything stays local.

## Connect your AI agent

See the [agent guide](agent-guide.md) — Claude Code, Codex, Cursor and any other MCP client, with copy-paste
commands.