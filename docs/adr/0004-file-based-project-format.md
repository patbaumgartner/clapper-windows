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
- Negative: concurrent writers must coordinate (the store uses file-level locking via atomic moves; the app will
  be the single writer per project).