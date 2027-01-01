# MCP tools

`clapper mcp` serves these 30 tools over standard input and output. They work on the same files as the app and the command line.

- **Times** are seconds from the start of the take. Numbers may be sent as numbers or as text.
- **Regions** (`x`, `y`, `width`, `height`) are fractions of the frame from 0 to 1. A region that sticks out of the frame is refused.
- `takeId` may be left out when the project has one take.
- Mistakes come back as readable results with `isError: true`, so an agent can correct itself.

## Read

| Tool | Arguments | Returns |
|---|---|---|
| `list_projects` | | Id, name and number of takes |
| `get_project` | `projectId` | Takes with length, size and state, plus totals |
| `get_transcript` | `projectId`, `takeId?` | Words with start and end |
| `get_sentences` | `projectId`, `takeId?` | One numbered sentence per line with its time; cut ones are marked |
| `get_event_log` | `projectId`, `takeId?`, `kind?`, `since?`, `until?` | What happened, one line per event, secrets masked |
| `get_frame` | `projectId`, `takeId?`, `time`, `outputPath?` | One frame as an image, also saved as PNG |
| `get_captions` | `projectId`, `takeId?` | Captions (SubRip) in the time of the finished video |
| `write_handout` | `projectId`, `takeId?`, `takeIds?` | A web page with every slide and what was said to it. Chapters divide it, so `find_slides` first |
| `list_proposals` | `projectId`, `status?` | Suggested edits: `proposed`, `accepted` or `rejected` |
| `get_stats` | `projectId` | Recorded time, number of suggestions, time saved |
| `list_export_profiles` | | `youtube`, `shorts`, `linkedin`, `x`, `gif` with their sizes |

## Suggest

Every suggestion carries a `reason` that the user reads next to it.

| Tool | Arguments | What it suggests |
|---|---|---|
| `rough_cut` | `projectId`, `takeId?`, `autoApprove?` | The built-in first pass. `autoApprove` accepts everything; only for users who asked for that |
| `propose_cut` | `projectId`, `takeId`, `start`, `end`, `reason` | Removing a part |
| `find_slides` | `projectId`, `takeId?` | A chapter for every slide, named after its title on Windows |
| `correct_transcript` | `projectId`, `takeId?`, `sentence?`, `text?`, `wrong?`, `right?` | Puts right what was misheard: one sentence, or a word everywhere. Applies at once, so ask first |
| `propose_sentence_cuts` | `projectId`, `takeId`, `sentences`, `reason` | Removing whole sentences by number, such as `3,7-9`. The cut falls into the pauses |
| `propose_speed_up` | …, `speed?` | Playing a part faster, 4x by default. Right for builds and test runs |
| `propose_zoom` | …, `x`, `y`, `width`, `height` | Moving the picture onto a region and back |
| `propose_blur` | …, `x`, `y`, `width`, `height` | Hiding a region. Several at once are fine |
| `propose_camera` | …, `place`, `size?` | Where the person is: a corner, `center`, `full`, `hidden`, or the middle of the circle such as `0.3,0.6` |
| `propose_title` | `projectId`, `takeId`, `start`, `end`, `text`, `reason?` | A line of text at the bottom |
| `propose_chapter` | `projectId`, `takeId`, `at`, `title` | A chapter |

## Decide, after the user agreed

| Tool | Arguments |
|---|---|
| `accept_proposal` | `projectId`, `proposalId` |
| `reject_proposal` | `projectId`, `proposalId` |

## Record what happened

| Tool | Arguments | |
|---|---|---|
| `log_event` | `projectId`, `takeId?`, `kind`, and the [fields of that kind](event-log.md#fields) | Without `time` it happens now |
| `flag_retake` | `projectId`, `takeId`, `time`, `phase` | `phase` is `start` or `end` |

## Projects and files

| Tool | Arguments | |
|---|---|---|
| `create_project` | `name` | |
| `import_video` | `projectId`, `videoPath`, `title?`, `cameraPath?` | Copies the file; the original stays |
| `transcribe` | `projectId`, `takeId?`, `language?`, `words?` | Runs whisper.cpp on this machine. Takes minutes for a long take |
| `export_video` | `projectId`, `takeId?` or `takeIds?`, `profile?` or `profiles?`, `captions?`, `camera?`, `background?`, `cleanVoice?`, `outputPath?` | Renders the accepted edits |

`takeIds` is a list such as `["take-2", "take-1"]`: these takes become one video, in this order, each with its own accepted edits. Without accepted chapters,
the title of each take becomes one.
`captions` is `off`, `srt`, `vtt` or `burn`. `camera` is `bottomRight`, `bottomLeft`, `topRight`, `topLeft` or `off`. `background` is `solid` or `blur`.
`outputPath` must end in the format of the profile, so a wrong path cannot replace another file.

There is no tool that deletes anything, on purpose.
