# Getting started

## 1. Install

**Windows:** download `clapper-setup-…-win-x64.exe` (or `…-win-arm64.exe`) from the
[latest release](https://github.com/patbaumgartner/clapper-windows/releases/latest) and start it. It installs the app and the command line for your
user, and downloads ffmpeg and speech to text if you do not have them. Skipped something? The app offers it at the top of its window.

All files of a release:

| File | What it is |
|---|---|
| `clapper-setup-….exe` | The installer for Windows |
| `clapper-app-…-win-….zip` | The desktop app without an installer: unpack it and start `Clapper.App.exe` |
| `clapper-…-win-x64.zip`, `…-linux-x64.tar.gz`, `…-osx-arm64.tar.gz`, … | The command line, with the shell hooks |
| `clapper-vscode-….vsix` | The VS Code extension |
| `SHA256SUMS.txt` | Checksums of all files |

.NET is included. The files are not code-signed yet, so Windows SmartScreen (and Gatekeeper on macOS) may ask before the first start.

**Without the installer**, `clapper setup` downloads what is missing:

| System | ffmpeg (6 or newer) | Speech to text |
|---|---|---|
| Windows | `clapper setup ffmpeg` or `winget install Gyan.FFmpeg` | `clapper setup whisper` |
| Debian, Ubuntu | `sudo apt install ffmpeg` | `clapper setup whisper` |
| macOS | `brew install ffmpeg-full` (the plain `ffmpeg` cannot draw titles) | `brew install whisper-cpp`, then `clapper setup whisper` for the model |

Check your machine:

```
clapper doctor
```

It lists what works and how to get what is missing.

## 2. Record in the app

1. Start **Clapper** and name your first project.
2. Press **Record**, pick screen, microphone and camera, and press **Start recording**. The window steps aside.
3. A small control stays on top. It is left out of the video.

   | Button | Shortcut | What it does |
   |---|---|---|
   | Chapter | Ctrl+Shift+F7 | Starts a new chapter. Name it later. |
   | Oops | Ctrl+Shift+F8 | Press when you slip, press again when you start over. The part in between is suggested as a cut. |
   | Stop | Ctrl+Shift+F9 | Saves the take. |

4. Press **Suggest edits**. Select a suggestion to see it in the preview, then accept it or keep things as they are.
5. Press **Export**. With more than one take, **Video** lets you choose between this take and all of them in one video.

To change when an edit starts or ends, select it and drag its edges on the timeline. Chapters can be dragged by their dot.

| Key | What it does |
|---|---|
| Space | Play or pause |
| ← → | Move by a second |
| ↑ ↓, then Enter or Delete | In the list of edits: pick one, then accept it or leave it out. The next one that waits is selected. |
| Delete | In the text: cut the selected sentences, or bring them back |
| I, O | Start or end the selected edit at the playhead |
| Ctrl+Z, Ctrl+Y | Take a change back, do it again |
| Esc | Cancel a drag, close what is open |

**Add an edit** makes your own cut, speed-up, zoom, hidden area,
title or chapter; for a zoom or a hidden area, drag the frame on the video.

If the app or the PC goes down while recording, the next start brings the take back. At most the last 15 minutes are lost.

### Slides

PowerPoint, Marp in the browser, and anything else that fills a screen: start the recording, then start the slideshow as always. Everything is recorded at full frame rate, and the
small control stays out of the video. Press **Chapter** (Ctrl+Shift+F7) when a new topic begins, or let **Chapters from slides** do it afterwards.

With two monitors, record the one with the slides; presenter view and notes stay private on the other. On the command line you can also name the
window. It comes to the front and its place on the screen is recorded, so leave it there:

```powershell
clapper record <project> --mic --window "PowerPoint Slide Show"
clapper record <project> --mic --window "My Marp deck"     # part of the browser title is enough
```

### A recorded lecture, from start to end

1. **Record** the screen with the slides, your microphone and your camera. Do not stop for a slip: pause, say the sentence again, go on.
2. **Suggest edits** finds filler words ("um", "ähm", "ehm"), long pauses and sentences you started over. **Accept all**, or go through them.
3. **Text** shows what you said, sentence by sentence, with everything that is cut struck out. Click a sentence to go there. Select one or more
   (Shift and Ctrl work) and press **Delete** to cut them, and again to bring them back.
   Double-click a sentence (or press **F2**) to correct a name that was misheard; the captions then have it right.
4. **Place yourself.** Go to a moment and drag your camera where you want to be; the dot on its edge makes it larger or smaller. **Camera** below the video
   has the corners, **Full screen** for the welcome or a question, and **Hidden** when the slide needs the room. Each counts from the playhead on, until the
   next one, and you glide from place to place. To correct a place, select it in **Edits** and drag again.
5. **Chapters from slides** suggests a chapter for every slide, with its title. Keep those you like and change a name right in the list. Slides you
   showed for less than ten seconds are left out.
6. **Export**, with captions if you like. Everything you see in the player is in the file. **Handout to read** adds a page for your students: every slide
   with what you said to it.

On the command line:

```powershell
clapper transcribe <project>
clapper sentences <project>                              # numbered; x is cut
clapper cut <project> --sentences 6-7                    # --restore brings them back
clapper slides <project>                                 # a chapter for every slide
clapper correct <project> --sentence 12 --text "The domain knows no database."
clapper correct <project> --replace cubernetes --with Kubernetes   # everywhere
clapper camera <project> --place full                    # from the beginning
clapper camera <project> --at 0:20 --place bottomRight
clapper camera <project> --at 12:30 --place 0.8,0.5 --size 0.6
clapper camera <project> --at 14:00 --place hidden
clapper handout <project>                                # every slide with what you said, as one page
```

## 3. Let Clapper know more

The more Clapper knows, the better its suggestions. All of this is optional.

**What you ran.** Install the [shell log](../tools/shell/README.md) once. Commands with their exit codes and durations then join
each recording by themselves, and long builds are sped up instead of cut.

**Which line you were on.** The [VS Code extension](../tools/vscode-clapper-extension/README.md) does the same for file and line.

**What you said.** Filler words, pauses, false starts and captions need a transcript. Clapper makes it on your machine with
[whisper.cpp](https://github.com/ggml-org/whisper.cpp). The installer fetches it; otherwise press **Install** in the app or run `clapper setup whisper` (200 MB).
**Suggest edits** then listens to the take first. On a laptop that can take almost as long as the recording itself, so start it and get a coffee.

**Teach it your words.** Names and terms such as Kubernetes or ArchUnit are heard right more often when Clapper knows them. Enter them above **Turn speech into
text**, or run `clapper words <project> --add "Kubernetes, ArchUnit"`. What you correct in the text joins them, so keep the lectures of a course in one project.

**Speak your language.** German, French, Italian, Spanish, Japanese and about 90 more work out of the box, with the filler words and the punctuation of the
language for the larger ones. The language is detected from the first half minute. If that goes wrong, click the language under the text and choose it, or run `clapper transcribe <project> --language de`.
Dialects, Swiss German among them, are written down in the standard language, with more mistakes.

For more accuracy, put a larger model such as [ggml-medium.bin](https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-medium.bin) (1.5 GB)
into `.clapper/models` in your home folder. The largest one is used.

## The same on the command line

```powershell
clapper new "Order service"
clapper devices                                          # monitors, microphones, cameras
clapper record <project> --mic --title "Checkout"        # Ctrl+C stops; --system-sound adds what the PC plays
clapper transcribe <project>
clapper rough-cut <project>
clapper proposals <project>
clapper accept <project> rc-001 rc-003                   # or --all
clapper export <project> --profiles youtube,shorts --captions srt --background blur
```

`<project>` is the id that `clapper new` and `clapper list` print. A project with several takes also needs `--take <id>`.

Recorded in several takes? One video from all of them, each with its own edits:

```powershell
clapper export <project> --all-takes                     # as they were recorded
clapper export <project> --takes <id>,<id>               # these, in this order
clapper chapters <project> --all-takes --youtube         # chapters to paste into YouTube
```

Your chapters move along. If you made none, the title of each take becomes one.

`clapper --help` lists everything.

Already have a video from OBS or the Game Bar? `clapper add <project> --video path\to\video.mp4`, or drop it into the app.

## Good to know

- **Removing Clapper:** uninstall it in the Windows settings. That also removes what it downloaded, but never your recordings.
- **Where things are:** `Videos\Clapper` (`~/Clapper` without a videos folder), as plain files. Set `CLAPPER_ROOT` to use another folder.
- **Large screens:** Clapper records with the graphics card when it can. `clapper doctor` says so. The fallback works everywhere but drops
  frames in 4K.
- **The sound of your PC:** switch on "Record the sound of this PC", or add `--system-sound`. It is mixed with your voice into one track. Use headphones,
  or the microphone hears the speakers too. Captions will include what others say. Saving takes about two minutes per recorded hour.
- **Linux** records X11 sessions. Under Wayland, record with your desktop's own tool and import the file.
