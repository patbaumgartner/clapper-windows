# Privacy

Clapper records screens, voices and code. This document states exactly what touches disk, what never does, and
what leaves the machine (answer: nothing).

## The promise

1. **No cloud.** No upload, no sync, no account, no license server, no update phoning home beyond
   `dotnet tool`/git updates you initiate yourself.
2. **No telemetry, no analytics, no crash reporting.** There is no code path that sends data anywhere.
3. **Local processing only.** Rendering (ffmpeg), transcription (whisper.cpp), editing (the core engine) all run
   on your machine.
4. **Your AI agent is your choice.** The MCP server runs locally on stdio. If the agent you connect (Claude Code,
   Codex, Cursor) is cloud-based, *that* agent's privacy model applies to what you show it — Clapper adds no
   network calls of its own.

## What is written to disk

Everything lives in `%USERPROFILE%\Videos\Clapper\projects\<project-id>` (configurable with `--root`):

| File | Content |
|---|---|
| `project.json` | Name, timestamps |
| `takes/*/meta.json` | Title, duration, resolution, status |
| `takes/*/video.mp4` | Your recording |
| `takes/*/transcript.json` | Words + timings of what you said |
| `takes/*/events.jsonl` | What you *did* — see below |
| `edits/` | Proposals and the accepted plan |
| `exports/` | Rendered videos |

Delete the folder, delete everything. There is nothing else.

## The event log, precisely

The event log is Clapper's differentiator, so here is the exact contract
([ADR-0005](adr/0005-event-log-and-secret-masking.md)):

- **Commands:** the command line, exit code, duration. **Free-text fields are secret-masked before writing** —
  API keys, tokens, passwords, connection strings and basic-auth URLs are replaced with `[redacted]`.
- **Focus:** app name, window title, and (with an editor extension, future) file + line.
- **Typing:** a character *count* per bucket. **Never the characters themselves.**
- **Clicks:** a count. **Never coordinates or content.**
- **Markers/notes:** whatever label/text you or your agent set (also masked).

Masking is conservative: it targets known secret shapes and `key=value`/`key: value` pairs, not prose, so
ordinary sentences stay readable.

## What the agent can see

The agent reads exactly what is on disk — masked logs, counts, transcripts. Because typing content is never
recorded and secrets are masked before disk, the agent cannot see them through Clapper either.

## Threat model (honest version)

- **Protects against:** Clapper leaking your data (it has no network code), secrets landing in logs, casual
  snooping of the log folder.
- **Does not protect against:** malware on your machine (it can read anything Clapper can), your screen
  *recording* containing visible secrets (that is why `propose_blur` exists — blur them in the edit), or a
  cloud agent you choose to feed transcripts to.
- **Recordings are yours.** Export, share, delete as you wish. No watermark, no license check, no expiry.