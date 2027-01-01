# ADR-0018: Clapper fetches its own tools, when asked

- **Status:** Accepted
- **Date:** 2027-01-01

## Context

Clapper needs ffmpeg, and whisper.cpp with a model for speech. Until now users installed ffmpeg with a package manager and unpacked whisper.cpp by hand,
added it to `PATH`, and found a model. Few people do that, and without it the best suggestions never appear. Nothing in the app said so at the start.

## Decision

1. **One downloader in the core** (`Setup/ToolInstaller`) for everyone: `clapper setup`, the **Install** button in the app, and the Windows installer, which simply
   runs `clapper setup`. This is the only network code in Clapper. It runs only when the user asks for it and sends nothing but the request for the file.
2. **Downloads are pinned** (`Setup/ToolDownload`): address, size and SHA-256 are in the source code. A file that does not match is refused. New versions come
   with a new Clapper, not by themselves.
3. **Everything goes into one folder without administrator rights**, `%LOCALAPPDATA%\Clapper\tools` (`~/.clapper/tools` on Linux). A copy the user installed wins.
   A download is complete before it replaces an older one.
4. **The app looks at every start.** ffmpeg missing: a card says so and stays. Speech missing: a card offers it, "Not now" puts it away for good, and **Suggest edits** offers it
   again when it would have helped.
5. **The model is `ggml-small-q5_1`** (190 MB): the multilingual small model, compressed. The full one is 490 MB, which is a lot to ask before the first recording. Larger models can be added.
6. **The installer is made with Inno Setup**, per user. MSIX needs a certificate. The tools are downloaded instead of included, which keeps it small, and ffmpeg's GPL build stays separate.
7. **Microsoft's C++ runtime is in our Windows downloads** (`runtime`), because whisper.cpp needs it and a fresh Windows does not have it. Setup puts it next to whisper.

## Consequences

- Positive: on a new PC, one installer leads to a working Clapper, captions included. The build server installs, checks and removes it with every change.
- Positive: macOS has no download for ffmpeg and whisper.cpp; `clapper setup` fetches the model there and names the Homebrew commands.
- Negative: we have to follow security fixes in ffmpeg and whisper.cpp and release for them.
- Negative: on Windows for ARM, ffmpeg is the x64 build, which Windows 11 translates. Who wants a native one can install it; it is found first.
