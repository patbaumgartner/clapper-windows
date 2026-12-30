# MCP tools reference

`clapper mcp` serves these 20 tools over MCP stdio. All tools work on the same plain-file store the CLI and the
app use — one source of truth. Errors come back as readable `isError` results, not protocol failures.

Conventions:

- **Times** are seconds from the start of the take.
- **Regions** (`x`, `y`, `width`, `height`) are normalized to `[0,1]` of the frame.
- `takeId` may be omitted when the project has exactly one take.

---

## Reading

### `list_projects`
Lists every project: id, name, take count, updated time.

### `get_project`
`{ projectId }` → project details: takes (id, title, duration, status, hasVideo, resolution) plus headline stats.

### `get_transcript`
`{ projectId, takeId? }` → word-timed transcript: `{ language, hasWordTimings, words: [{ start, end, text }] }`.

### `get_event_log`
`{ projectId, takeId?, kind?, since?, until? }` → what happened, one line per event. `kind` filters to
`command | focus | typing | click | marker | note`. Secrets are already masked.

### `list_proposals`
`{ projectId, status? }` → edit proposals (`proposed | accepted | rejected`), newest first.

### `get_stats`
`{ projectId }` → recorded seconds, proposal counts, cut seconds, speed-up savings, estimated saved time.

### `list_export_profiles`
→ `youtube` (1920×1080), `shorts` (1080×1920), `linkedin` (1920×1080), `x` (1280×720).

### `get_frame`
`{ projectId, takeId?, time, outputPath? }` → extracts one PNG frame at `time` so you can *see* the screen before
proposing a zoom or blur. Requires a recorded video + ffmpeg.

---

## Proposing

### `rough_cut`
`{ projectId, takeId?, autoApprove? }` → runs the built-in first pass over the take: filler words, pauses, dead
air, doubled words, restarts, and build/test speed-ups. Creates proposals. `autoApprove: "true"` accepts them all
— only when the user explicitly asked for no review.

### `propose_cut`
`{ projectId, takeId, start, end, reason }` → proposes removing a range.

### `propose_speed_up`
`{ projectId, takeId, start, end, speed?, reason }` → proposes playing a range faster (default 4x). The right
move for builds and test runs.

### `propose_zoom`
`{ projectId, takeId, start, end, x, y, width, height, reason }` → proposes zooming into a frame region (e.g.
onto the line being typed).

### `propose_blur`
`{ projectId, takeId, start, end, x, y, width, height, reason }` → proposes blurring a region (e.g. a visible
API key).

### `propose_chapter`
`{ projectId, takeId, at, title }` → proposes a chapter marker. Point chapters (`at` alone) become a chapter
with its title embedded in exports and shown as YouTube-ready text.

### `propose_title`
`{ projectId, takeId, start, end, text }` → proposes a lower-third title over a range (intro card, name
overlay, step label).

### `flag_retake`
`{ projectId, takeId, time, phase }` → marks `start` or `end` of a retake the user flagged. A start/end pair
becomes a cut proposal on the next `rough_cut`.

---

## Disposing (after the user agrees)

### `accept_proposal`
`{ projectId, proposalId }` → accepts a proposal into the render plan.

### `reject_proposal`
`{ projectId, proposalId }` → rejects a proposal; kept for audit, never rendered.

---

## Rendering

### `export_video`
`{ projectId, takeId?, profile?, outputPath? }` → compiles the accepted plan and renders it with ffmpeg.
Requires a recorded take and ffmpeg on PATH. `profile` defaults to `youtube`.

---

## Logging (agents can write too)

### `log_event`
`{ projectId, takeId, kind, command?, exitCode?, app?, window?, note?, ... }` → records what happened during a
recording, exactly like the CLI and the shell hook do: `command` (with exit code and duration), `focus`,
`marker`, `note` and more. Free text is secret-masked before disk. Use this so your edits are reasoned about
from real events — the same data the rough cut uses.

---

## Design rules

1. **Agents propose; users dispose.** No tool applies a cut directly. `accept_proposal` exists for the explicit
   "I reviewed it, accept it" case.
2. **Every proposal carries a reason** in plain language for the review screen.
3. **The log the agent reads is the masked log.** Secrets never reach the agent through Clapper.