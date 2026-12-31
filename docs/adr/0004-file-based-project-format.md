# ADR-0004: File-based project format

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

The store must be: inspectable by humans and agents without special tools, durable across crashes, mergeable
with ordinary file tooling (git, backup software), and simple enough that an agent can reason about a project by
reading files.

## Decision

Every project is a folder under `%USERPROFILE%\Videos\Clapper\projects\<project-id>`:

```
project.json                  metadata: id, name, timestamps, brand kit
takes/<take-id>/
  meta.json                   duration, video file, resolution, status
  camera.mp4                  the camera, when one was recorded
  video.mp4                   the recording (written in 15-minute chunks while recording, ADR-0012)
  transcript.json             words with start/end seconds, segments
  events.jsonl                one JSON event per line, append-only
edits/
  proposals/<edit-id>.json    every proposal, one file each
  plan.json                   the accepted edits — the render truth, rewritten on every accept/reject
exports/<timestamp>-<profile>.mp4
brandkits/<brand-kit-id>.json
```

Rules:

1. **JSON for structure, JSON Lines for the event log.** The log is append-only; one object per line means a crash
   can corrupt at most the last line, and `grep`/agents can stream it.
2. **Atomic writes:** every JSON file is written to a temp file and moved over the target
   (`File.Move(overwrite: true)`), so a crash mid-write never leaves a half-written file.
3. **plan.json is derived, never hand-edited.** It always mirrors the accepted proposals; the store rewrites it on
   every status change, so the two can never drift.
4. **UTF-8 without BOM**, camelCase property names, nulls omitted — friendly to every JSON tool in the ecosystem.
5. **IDs embed a timestamp plus a per-store counter** (`prj-20261228-190611762-001-slug`): sortable, unique even
   for entities created in the same millisecond, and self-documenting.

## Consequences

- Positive: agents can read a whole project with `cat`; users can back it up with drag-and-drop.
- Positive: no database to migrate, no ORM, no schema drift.
- Negative: no database-level query performance — irrelevant at the scale of personal video projects.
- Negative: the app, the command line and an agent can write at the same time. Each write is atomic and uses its own
  temporary file; the last one wins.

## Amended in 0.3.0

- **Ids are checked** before they become a path. They arrive from agents, and `../..` must not leave the store.
- **Numbers of rough-cut proposals (`rc-001`) count per project**, not per take. Before, the rough cut of a second take
  overwrote the proposals of the first, accepted ones included.
- **A new rough cut replaces only its own waiting proposals.** Decisions and the suggestions of agents stay.
- **Damaged files are skipped**, so one of them does not hide the rest of the project.
- **The start of a take is corrected** when it is saved: the capture ends at a known moment and has a known length. Events
  with a wall-clock time move with it. That is the one time an event log is rewritten.
