# Privacy

Clapper records screens, voices and code. This page says exactly what is written to disk, and that nothing of it leaves your machine.

## The promise

1. **No cloud.** No upload, no sync, no account, no update check.
2. **No telemetry.** Clapper goes online for one thing only: to download ffmpeg, whisper.cpp or a speech model, when you press **Install**, run
   `clapper setup`, or leave them ticked in the installer. The files come from GitHub and Hugging Face, which see your IP address as with any download. Nothing about you or your
   recordings is sent.
3. **Everything runs locally:** recording and rendering (ffmpeg), speech to text (whisper.cpp), the suggestions (Clapper itself).
4. **Your agent is your choice.** The MCP server talks to the agent you connect over standard input and output. If that agent runs in a
   cloud, its privacy rules apply to what it reads, including frames of your video when it asks for them.

## What is on disk

Everything is in `Videos\Clapper` (or `CLAPPER_ROOT`):

| File | Content |
|---|---|
| `project.json`, `takes/*/meta.json` | Names, times, resolution |
| `takes/*/video.mp4`, `camera.mp4` | Your recording |
| `takes/*/system-sound.pcm` | What your PC played, while recording with that switched on. Deleted once it is part of the video |
| `takes/*/events.jsonl` | What you did, see below |
| `takes/*/transcript.json` | What you said, if you transcribed it |
| `edits/`, `exports/`, `brandkits/` | Suggestions, decisions, finished videos, colors |

Three things live elsewhere:

- **Settings** of the app (last screen, microphone and camera, and which switches were on): `%APPDATA%\Clapper\settings.json`.
- **Downloaded tools**, if you asked for them: `%LOCALAPPDATA%\Clapper\tools` (`~/.clapper/tools` on Linux and macOS).
- **Staged events** of the shell log and the VS Code extension, only if you installed them: `%LOCALAPPDATA%\Clapper\staging`
  (`~/.clapper/staging` on Linux and macOS). They are commands you ran *whether or not* a recording was running, with secrets masked.
  Clapper picks out what belongs to a take and drops entries older than 14 days whenever it reads the file.

Delete these folders and nothing is left. Audio extracted for whisper goes to the temp folder and is deleted right after, and so
do the pictures for a handout. Edge (or Chrome) prints the PDF on your PC, with an empty profile of its own, from a page that loads nothing.

## The event log

| What | What is stored | When |
|---|---|---|
| Front window | Program name and window title | While recording, on Windows. Switch: "Remember what I do" / `--no-activity` |
| Typing | **How many** keys were pressed. Never which ones; the code does not look at them | As above |
| Clicks | **Where** you clicked in the recorded picture | Only if you switch on "Suggest zooms where I click" / `--track-clicks`. Off by default |
| Commands | Command line, exit code, duration | Only with the shell log |
| Editor | File name and line, never the content | Only with the VS Code extension, while its logging is on |
| Chapters, retakes, notes | What you or your agent entered | When you do |

**Secrets are masked before anything is written.** API keys, tokens, passwords in options, variables, URLs and connection strings become
`[redacted]`; see [the event log](event-log.md#secret-masking). Masking recognizes shapes, so an unusual secret can slip through.

## The sound of your PC

Off by default. "Record the sound of this PC" / `--system-sound` records everything the PC plays, from every program: notifications, and the voices of others in a call.
Ask them first.

## What this does not protect against

- **Secrets visible in the video.** Use "Hide an area". It replaces the area with a few averaged colors, so the detail is gone from the export.
  The original recording still shows it.
- **Window titles** can say more than you like, for example the subject of a mail. Close what does not belong in the recording, or switch the log off.
- **Malware** on your machine can read whatever you can.
