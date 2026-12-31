# ADR-0015: A quiet app around a live preview

- **Status:** Accepted
- **Date:** 2026-12-31

## Context

The first app was a form: lists, buttons and a status line. Deciding about "Cut 5.9–6.4s" without seeing it is guessing, and the review is the heart of
Clapper ([ADR-0007](0007-proposal-approval-model.md)).

## Decision

1. **The video is the center.** The player shows the take the way the finished video will look: it skips cuts, speeds up, zooms, covers and shows titles, from the same
   render plan as the export. Selecting a suggestion shows it before it is accepted.
2. **One color per kind of edit**, the same on the cards and on the timeline. What changes the length fills the bar; what lies on the picture has its own lane.
3. **Plain words.** "Keep as is" instead of "Reject", "Hide an area" instead of "Blur". No ids, no jargon.
4. **Few things at a time.** Recording and export are sheets that appear when needed. Progress and messages share one place.
5. **Light and dark follow Windows**, including the title bar, also while the app runs.
6. **No UI library.** WPF with our own styles, for the same reasons as everywhere else ([ADR-0002](0002-tech-stack.md)). Fonts and symbols are the ones of Windows.
7. **Usable without a mouse and without seeing it.** Every control has a name, focus is visible, and changes made by assistive tools count like typing.
8. **The recording control is left out of the capture** (`WDA_EXCLUDEFROMCAPTURE`), so it can stay in view.
9. **The app watches the project folder** and shows what an agent or the command line changes.

## Consequences

- Positive: a decision takes a glance instead of a guess, and an export holds no surprises.
- Negative: the preview is close, not identical: a hidden area is a flat gray there, captions and logo are not shown.
- Negative: the player depends on the codecs of Windows. For files it cannot play, editing and exporting still work.
