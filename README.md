<p align="center">
  <img src="assets/icon/clapper-512.png" width="112" alt="">
</p>

<h1 align="center">Clapper</h1>

<p align="center">
  The screen recorder for tutorials and lectures on Windows that knows what you did, not just what you said.<br>
  Open source. Everything stays on your PC.
</p>

<p align="center">
  <a href="https://github.com/patbaumgartner/clapper-windows/actions/workflows/ci.yml"><img src="https://github.com/patbaumgartner/clapper-windows/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI"></a>
  <a href="https://github.com/patbaumgartner/clapper-windows/releases/latest"><img src="https://img.shields.io/github/v/release/patbaumgartner/clapper-windows" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/patbaumgartner/clapper-windows" alt="Apache 2.0"></a>
</p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/app-dark.png">
  <img src="docs/images/app-light.png" alt="Clapper with a lecture: a slide with the lecturer in a round picture beside it, a timeline with colored edits below, and on the right the spoken text with cut sentences struck out">
</picture>

## Why another recorder?

Other tools only have your words. They hear *"okay, so that passed"* and guess.
Clapper also keeps a log of what happened while you recorded:

```
0:12  ./mvnw test        exit 0 after 19.7 s
0:32  OrderService.java  line 44
0:35  chapter            The checkout method
```

So it can suggest edits with a reason: speed the test run up instead of cutting it, zoom onto the click, cut the
sentence you started over. **Every suggestion waits for your yes.**

## Install

Download `clapper-setup-…-win-x64.exe` from the [latest release](https://github.com/patbaumgartner/clapper-windows/releases/latest) and start it.
(There is a `win-arm64` one too.)

It needs no administrator rights and also fetches what Clapper works with: [ffmpeg](https://ffmpeg.org) to record and export,
[whisper.cpp](https://github.com/ggml-org/whisper.cpp) to understand what you say, on your PC.

Prefer a zip, or on Linux or macOS? See [Getting started](docs/getting-started.md#1-install).

The installer is not code-signed yet, so Windows SmartScreen may ask: **More info**, then **Run anyway**.

Want the newest state? The [snapshot](https://github.com/patbaumgartner/clapper-windows/releases/tag/snapshot) is rebuilt with every change on `main`.

## How it works

1. **Record.** Pick a screen, microphone and camera, and the sound of your PC if you need it. A small control stays on top while you work; it never shows up in the video.
2. **Suggest edits.** Clapper finds pauses, filler words, false starts, long builds and clicks worth a zoom.
3. **Decide.** Select a suggestion to see it in the preview. Accept it, keep things as they are, or add your own cut, zoom, title or hidden area.
   Or switch to **Text**, read what you said and cut whole sentences.
4. **Place yourself.** Drag your camera anywhere in the video, make it larger, full screen or hide it. From one moment to the next you glide to the new place.
5. **Export** for YouTube, Shorts, LinkedIn, X or as a GIF, with captions, chapters and your camera where you put it.
   For a lecture, add a handout: one page with every slide and what you said to it.

## Bring your own AI agent

Claude Code, Codex, Cursor and other [MCP](https://modelcontextprotocol.io) clients can read the transcript and the log,
look at frames, and suggest edits. The app shows them as they arrive.

```powershell
claude mcp add clapper -- clapper mcp
```

See the [agent guide](docs/agent-guide.md).

## What runs where

| | Windows 10/11 | Linux | macOS |
|---|:---:|:---:|:---:|
| Desktop app | ✓ | | |
| Command line, export, captions, MCP server | ✓ | ✓ | ✓ |
| Screen recording | ✓ | X11 only | import a video |
| Shell log | PowerShell, Git Bash, WSL | bash, zsh, PowerShell | bash, zsh |

The command line has everything the app has. Try the whole loop without a camera:

```
clapper doctor     # what is installed, and how to get what is missing
clapper setup      # downloads what is missing
clapper demo       # builds a demo project and exports it
```

## Documentation

- [Getting started](docs/getting-started.md): install, first recording, captions
- [Agent guide](docs/agent-guide.md) and [MCP tools](docs/mcp-tools.md)
- [Shell log](tools/shell/README.md) and [VS Code extension](tools/vscode-clapper-extension/README.md)
- [Privacy](docs/privacy.md): what is written to disk, precisely
- [Use cases](docs/use-cases.md), [architecture](docs/architecture.md), [event log format](docs/event-log.md) and [decisions](docs/adr)

## Build it yourself

```powershell
git clone https://github.com/patbaumgartner/clapper-windows.git
cd clapper-windows
dotnet test Clapper.slnx                 # .NET 10 SDK; renders and records with the real ffmpeg
dotnet run --project src/Clapper.App
```

Contributions are welcome: [CONTRIBUTING.md](CONTRIBUTING.md). Clapper is licensed under [Apache 2.0](LICENSE).

Made by [Patrick Baumgartner](https://patbaumgartner.com) · [contact@patbaumgartner.com](mailto:contact@patbaumgartner.com)
